#Requires -Version 5.1
# v102 reproduction: exact current baseline, both queues in fixed mode;
# no component benchmark. Existing v99 test sources remain unchanged.
<#
Reproduce the focused v102 preservation regressions using the existing v99 harness. Does NOT build/package the product.
All supplied sources and runtime directories are read-only inputs. Only DLLs
are copied into a NEW output directory; no VM settings, ROMs, music, mounted
media or personal Config/Data folders are imported. Test EXE/config/logs stay
inside OutputRoot. Do not run alongside performance/tape measurements.

The optional -NativePlayback emits a quiet 1-kHz test tone (peak1000 PCM16)
twice, once per runtime. It creates only a hidden owner HWND and never changes
Windows volume, endpoint selection or registry. It is NOT an audible-quality,
physical-latency or Windows7 certification test. Without the switch no real
Windows sound device is opened. The test programs target .NET4/x86; this runner
requires Windows PowerShell5.1 (or PowerShell7 on Windows) for async log capture.

Example (use your existing source/runtime paths and a new scratch destination):
  .\RunFocusedTests.ps1 -BaselineSourceRoot L:\baseline-source `
    -CandidateSourceRoot L:\candidate-source -BaselineRuntime L:\baseline-runtime `
    -CandidateRuntime L:\candidate-runtime -OutputRoot L:\scratch\audio-run-01

Observe WORK_RULES.md/workspace.json and workspace_guard.py before using this
script as part of a project build/release workflow. No Git or release mutation
is performed here. A fresh OutputRoot is mandatory; nothing is overwritten.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$BaselineSourceRoot,
    [Parameter(Mandatory=$true)][string]$CandidateSourceRoot,
    [Parameter(Mandatory=$true)][string]$BaselineRuntime,
    [Parameter(Mandatory=$true)][string]$CandidateRuntime,
    [Parameter(Mandatory=$true)][string]$OutputRoot,
    [switch]$NativePlayback
)
$ErrorActionPreference = 'Stop'
$audio99Root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\AudioV99'))
Set-StrictMode -Version 2.0

# Use the 32-bit .NET Framework compiler even on an x64 development computer.
$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Compiler not found: $csc" }

function Resolve-InputDirectory([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "Input directory missing: $Path" }
    return (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\','/')
}
function Is-Inside([string]$Path, [string]$Directory) {
    return $Path.Equals($Directory, [StringComparison]::OrdinalIgnoreCase) -or
        $Path.StartsWith($Directory.TrimEnd('\','/') + '\', [StringComparison]::OrdinalIgnoreCase)
}
function Require-File([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Required file missing: $Path" }
    return [IO.Path]::GetFullPath($Path)
}

$baselineSource = Resolve-InputDirectory $BaselineSourceRoot
$candidateSource = Resolve-InputDirectory $CandidateSourceRoot
$baselineInput = Resolve-InputDirectory $BaselineRuntime
$candidateInput = Resolve-InputDirectory $CandidateRuntime
$testProject = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$destination = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\','/')
if (-not [IO.Path]::IsPathRooted($OutputRoot)) { throw 'OutputRoot must be an explicit absolute path.' }
if (Test-Path -LiteralPath $destination) { throw "OutputRoot already exists; choose a new directory: $destination" }
if ($destination -eq [IO.Path]::GetPathRoot($destination).TrimEnd('\','/')) { throw 'A drive root is not a test output directory.' }
foreach ($inputPath in @($baselineSource,$candidateSource,$baselineInput,$candidateInput)) {
    if ((Is-Inside $destination $inputPath) -or (Is-Inside $inputPath $destination)) {
        throw "OutputRoot must be separate from every source/runtime input: $inputPath"
    }
}

$required = [ordered]@{
    BaselineFrame = (Require-File (Join-Path $baselineSource 'src\ZXMAK2.Host\Entities\FrameSound.cs'))
    CandidateFrame = (Require-File (Join-Path $candidateSource 'src\ZXMAK2.Host\Entities\FrameSound.cs'))
    CandidateInterface = (Require-File (Join-Path $candidateSource 'src\ZXMAK2.Host\Interfaces\IFrameSound.cs'))
    CandidateDirectSound = (Require-File (Join-Path $candidateSource 'src\ZXMAK2.Host.WinForms\Mdx\DirectSound.cs'))
    MixerProbe = (Require-File (Join-Path $audio99Root 'MixerSilenceRegression.cs'))
    QueueProbe = (Require-File (Join-Path $audio99Root 'QueuePacingProbe.cs'))
    CursorProbe = (Require-File (Join-Path $audio99Root 'CursorSafetyProbe.cs'))
    RecoveryProbe = (Require-File (Join-Path $testProject 'tests\AudioV99\SoundRecoveryProbe99.cs'))
}
if ($NativePlayback) { $required.NativeProbe = Require-File (Join-Path $audio99Root 'NativePlaybackProbe.cs') }

# Resolve and validate inputs before creating any output.
foreach ($runtime in @($baselineInput,$candidateInput)) {
    $managed = Join-Path $runtime 'Lib\Managed'
    if (-not (Test-Path -LiteralPath $managed -PathType Container)) { $managed = $runtime }
    foreach ($name in @('ZXMAK2.Host.dll','ZXMAK2.Host.WinForms.dll','ZXMAK2.DirectX.dll')) {
        [void](Require-File (Join-Path $managed $name))
    }
}

[void](New-Item -ItemType Directory -Path $destination)
$logs = Join-Path $destination 'logs'
$sources = Join-Path $destination 'test-source'
$standalone = Join-Path $destination 'standalone'
foreach ($directory in @($logs,$sources,$standalone)) { [void](New-Item -ItemType Directory -Path $directory) }
$utf8 = New-Object Text.UTF8Encoding($false)
$results = New-Object 'System.Collections.Generic.List[object]'
$inputFiles = New-Object 'System.Collections.Generic.List[object]'
$commandFile = Join-Path $destination 'commands.jsonl'
$testConfig = @'
<?xml version="1.0"?>
<configuration>
  <runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1"><probing privatePath="Lib\Managed" /></assemblyBinding></runtime>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.0,Profile=Client" /></startup>
</configuration>
'@

function Quote-ProcessArgument([string]$Value) {
    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') { return $Value }
    $escaped = [regex]::Replace($Value, '(\\*)"', '$1$1\"')
    $escaped = [regex]::Replace($escaped, '(\\+)$', '$1$1')
    return '"' + $escaped + '"'
}
function Invoke-LoggedProcess([string]$Name, [string]$Executable, [string[]]$Arguments,
    [string]$WorkingDirectory, [int]$TimeoutSeconds) {
    $argumentLine = (($Arguments | ForEach-Object { Quote-ProcessArgument $_ }) -join ' ')
    $record = [ordered]@{ name=$Name; executable=$Executable; arguments=@($Arguments);
        commandLine=((Quote-ProcessArgument $Executable)+' '+$argumentLine);
        workingDirectory=$WorkingDirectory; timeoutSeconds=$TimeoutSeconds;
        startedUtc=[DateTime]::UtcNow.ToString('o') }
    [IO.File]::AppendAllText($commandFile, (($record | ConvertTo-Json -Compress -Depth 5)+[Environment]::NewLine), $utf8)
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName=$Executable; $info.Arguments=$argumentLine; $info.WorkingDirectory=$WorkingDirectory
    $info.UseShellExecute=$false; $info.CreateNoWindow=$true; $info.WindowStyle='Hidden'
    $info.RedirectStandardOutput=$true; $info.RedirectStandardError=$true
    $process = New-Object Diagnostics.Process
    $process.StartInfo=$info
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $timedOut=$false
    try {
        if (-not $process.Start()) { throw "Process failed to start: $Name" }
        $stdout=$process.StandardOutput.ReadToEndAsync()
        $stderr=$process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds*1000)) {
            $timedOut=$true
            $process.Kill() # Only this exact child test/compiler process.
            if (-not $process.WaitForExit(5000)) { throw "Could not terminate timed-out child PID $($process.Id): $Name" }
        }
        $process.WaitForExit()
        $timer.Stop()
        [IO.File]::WriteAllText((Join-Path $logs ($Name+'.stdout.txt')), $stdout.Result, $utf8)
        [IO.File]::WriteAllText((Join-Path $logs ($Name+'.stderr.txt')), $stderr.Result, $utf8)
        $result = [ordered]@{ name=$Name; exitCode=$process.ExitCode; timedOut=$timedOut;
            wallMilliseconds=$timer.Elapsed.TotalMilliseconds }
        $results.Add([pscustomobject]$result)
        if ($timedOut) { throw "$Name exceeded the $TimeoutSeconds-second bound; see logs." }
        if ($process.ExitCode -ne 0) { throw "$Name failed with exit code $($process.ExitCode); see logs." }
        Write-Host ("PASS {0} ({1:F0} ms)" -f $Name,$timer.Elapsed.TotalMilliseconds)
    }
    finally { $process.Dispose() }
}
function Copy-TrackedInput([string]$Original, [string]$Target) {
    $hash = (Get-FileHash -LiteralPath $Original -Algorithm SHA256).Hash
    $parent=Split-Path -Parent $Target
    if (-not (Test-Path -LiteralPath $parent)) { [void](New-Item -ItemType Directory -Path $parent -Force) }
    Copy-Item -LiteralPath $Original -Destination $Target
    if ((Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash -ne $hash) { throw "Copy verification failed: $Original" }
    $inputFiles.Add([pscustomobject]@{ source=$Original; copy=$Target; sha256=$hash })
}
function Copy-RuntimeLibraries([string]$InputDirectory, [string]$Label) {
    $sandbox=Join-Path $destination $Label
    [void](New-Item -ItemType Directory -Path $sandbox)
    $libraryRoot=Join-Path $InputDirectory 'Lib'
    if (Test-Path -LiteralPath (Join-Path $libraryRoot 'Managed') -PathType Container) {
        foreach ($file in Get-ChildItem -LiteralPath $libraryRoot -Recurse -File -Filter '*.dll') {
            $relative=$file.FullName.Substring($InputDirectory.Length).TrimStart('\','/')
            Copy-TrackedInput $file.FullName (Join-Path $sandbox $relative)
        }
    }
    else {
        foreach ($file in Get-ChildItem -LiteralPath $InputDirectory -File -Filter '*.dll') {
            Copy-TrackedInput $file.FullName (Join-Path $sandbox $file.Name)
        }
    }
    return $sandbox
}
function Managed-References([string]$RuntimeDirectory, [string[]]$Exclude=@()) {
    $managed=Join-Path $RuntimeDirectory 'Lib\Managed'
    if (-not (Test-Path -LiteralPath $managed)) { $managed=$RuntimeDirectory }
    return @(Get-ChildItem -LiteralPath $managed -File -Filter '*.dll' |
        Where-Object { $_.Name -notin $Exclude } | ForEach-Object { '/r:'+$_.FullName })
}
function Compile-Probe([string]$Name, [string]$Executable, [string[]]$References, [string[]]$Code) {
    $arguments=@('/nologo','/unsafe','/optimize+','/platform:x86','/target:exe',
        '/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',('/out:'+$Executable))+
        @($References)+@($Code)
    Invoke-LoggedProcess ('compile-'+$Name) $csc $arguments (Split-Path -Parent $Executable) 90
    [IO.File]::WriteAllText(($Executable+'.config'), $testConfig, $utf8)
}

$status='FAILED'
try {
    $baselineSandbox=Copy-RuntimeLibraries $baselineInput 'baseline-runtime'
    $candidateSandbox=Copy-RuntimeLibraries $candidateInput 'candidate-runtime'
    $copied=[ordered]@{}
    foreach ($entry in $required.GetEnumerator()) {
        $target=Join-Path $sources ($entry.Key+'.cs')
        Copy-TrackedInput $entry.Value $target
        $copied[$entry.Key]=$target
    }
    # This deliberately changes only the type identifier and its constructors
    # in an OUTPUT-ONLY test copy. Original baseline source remains untouched.
    $baselineText=[IO.File]::ReadAllText($copied.BaselineFrame)
    if ($baselineText -notmatch '\bclass\s+FrameSound\b') { throw 'Baseline FrameSound class not found.' }
    $renamed=[regex]::Replace($baselineText,'\bFrameSound\b','BaselineFrameSound')
    $baselineRenamed=Join-Path $sources 'BaselineFrameSound.renamed.cs'
    [IO.File]::WriteAllText($baselineRenamed,$renamed,$utf8)
    [IO.File]::WriteAllText((Join-Path $destination 'baseline-rename.txt'),
        'BaselineFrameSound.renamed.cs is an output-only copy: regex word-boundary FrameSound -> BaselineFrameSound. No behavior changed.', $utf8)

    $mixerExe=Join-Path $standalone 'MixerSilenceRegression.exe'
    Compile-Probe 'mixer' $mixerExe @() @($copied.MixerProbe,$copied.CandidateInterface,$copied.CandidateFrame,$baselineRenamed)
    Invoke-LoggedProcess 'mixer-exact-pcm' $mixerExe @() $standalone 120
    # Correctness only. Parent owns all accepted serialized performance measurements.

    foreach ($variant in @('baseline','candidate')) {
        $runtime=if ($variant -eq 'baseline') { $baselineSandbox } else { $candidateSandbox }
        $queueExe=Join-Path $runtime 'QueuePacingProbe.exe'
        Compile-Probe ('queue-'+$variant) $queueExe (Managed-References $runtime) @($copied.QueueProbe)
        $queueArguments=@() # Both frozen v101 and v102 already use corrected publication order.
        Invoke-LoggedProcess ('queue-'+$variant) $queueExe $queueArguments $runtime 30
    }

    $cursorExe=Join-Path $standalone 'CursorSafetyProbe.exe'
    Compile-Probe 'cursor-safety' $cursorExe @() @($copied.CursorProbe)
    Invoke-LoggedProcess 'cursor-safety' $cursorExe @($candidateSandbox) $standalone 120

    $recoveryExe=Join-Path $candidateSandbox 'SoundRecoveryProbe99.exe'
    $recoveryRefs=Managed-References $candidateSandbox @('ZXMAK2.Host.WinForms.dll','ZXMAK2.DirectX.dll')
    Compile-Probe 'sound-recovery' $recoveryExe $recoveryRefs @($copied.RecoveryProbe,$copied.CandidateDirectSound)
    Invoke-LoggedProcess 'sound-recovery-fake-boundary' $recoveryExe @() $candidateSandbox 45

    if ($NativePlayback) {
        Write-Host 'Native tests will now emit a quiet 1-kHz tone. No Windows audio settings will be changed.'
        foreach ($variant in @('baseline','candidate')) {
            $runtime=if ($variant -eq 'baseline') { $baselineSandbox } else { $candidateSandbox }
            $nativeExe=Join-Path $runtime 'NativePlaybackProbe.exe'
            Compile-Probe ('native-'+$variant) $nativeExe (Managed-References $runtime) @($copied.NativeProbe)
            Invoke-LoggedProcess ('native-'+$variant) $nativeExe @() $runtime 30
        }
    }

    # Check that neither provided runtimes nor source/test inputs were altered.
    foreach ($input in $inputFiles) {
        if ((Get-FileHash -LiteralPath $input.source -Algorithm SHA256).Hash -ne $input.sha256) {
            throw "Read-only input changed during tests: $($input.source)"
        }
    }
    $status='PASS'
}
finally {
    $inputFiles | Export-Csv -LiteralPath (Join-Path $destination 'input-copy-sha256.csv') -NoTypeInformation -Encoding UTF8
    $summary=[ordered]@{ status=$status; baselineSourceRoot=$baselineSource; candidateSourceRoot=$candidateSource;
        baselineRuntime=$baselineInput; candidateRuntime=$candidateInput; compiler=$csc;
        nativePlaybackRequested=[bool]$NativePlayback; results=@($results.ToArray());
        limitations='Focused tests only: no guest/media run, no audible-quality certification, no physical audio latency or native Windows7 verification. No performance measurements were requested by this runner.' }
    [IO.File]::WriteAllText((Join-Path $destination 'summary.json'),($summary | ConvertTo-Json -Depth 8),$utf8)
}
Write-Host "Focused tests completed. Logs, exact commands, copied source and SHA256 manifest: $destination"


