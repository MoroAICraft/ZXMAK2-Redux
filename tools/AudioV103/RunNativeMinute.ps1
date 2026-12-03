param(
    [Parameter(Mandatory=$true)][string]$Runtime,
    [Parameter(Mandatory=$true)][string]$WorkDirectory,
    [ValidateSet('Sound','Time')][string]$SyncMode='Sound'
)
$ErrorActionPreference='Stop'
# Reserve NATIVE_GO with the parent before running; do not overlap GUI playback.
# Opens the default output only, with a hidden owner; never changes Windows volume.
$taskSource=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$taskRoot=[IO.Path]::GetFullPath((Join-Path $taskSource '..'))
$taskRuntime=[IO.Path]::GetFullPath($Runtime).TrimEnd('\')
$taskWork=[IO.Path]::GetFullPath($WorkDirectory).TrimEnd('\')
if(!$taskRuntime.StartsWith($taskRoot.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or
   !$taskWork.StartsWith((Join-Path $taskRoot 'probes').TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or
   $taskRuntime.StartsWith($taskWork+'\',[StringComparison]::OrdinalIgnoreCase) -or
   $taskWork.StartsWith($taskRuntime+'\',[StringComparison]::OrdinalIgnoreCase) -or
   (Test-Path -LiteralPath $taskWork)){throw 'Use private task runtime and NEW independent task/probes output.'}
$taskCopy=Join-Path $taskWork 'runtime'
$taskLogs=Join-Path $taskWork 'logs'
New-Item -ItemType Directory -Path $taskCopy,$taskLogs | Out-Null
foreach($taskName in @('Test.exe.config','ROMS.PAK','boot.zip')) {
    Copy-Item -LiteralPath (Join-Path $taskRuntime $taskName) -Destination $taskCopy
}
foreach($taskName in @('Lib','Config','Resources')) {
    Copy-Item -LiteralPath (Join-Path $taskRuntime $taskName) -Destination (Join-Path $taskCopy $taskName) -Recurse
}
New-Item -ItemType Directory -Path (Join-Path $taskCopy 'Data\Temp') -Force | Out-Null
Get-ChildItem -LiteralPath $taskCopy -Recurse -File | ForEach-Object {
    [pscustomobject]@{File=$_.FullName.Substring($taskCopy.Length+1);SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}
} | Export-Csv -LiteralPath (Join-Path $taskLogs 'input-manifest.csv') -NoTypeInformation -Encoding UTF8
$taskRefs=@(Get-ChildItem -LiteralPath (Join-Path $taskCopy 'Lib\Managed') -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
$taskPrograms=[ordered]@{
    NativePlaybackProbe=@((Join-Path $taskSource 'tools\AudioV99\NativePlaybackProbe.cs'));
    LiveVmMinuteProbe=@((Join-Path $PSScriptRoot 'LiveVmMinuteProbe.cs'),(Join-Path $taskSource 'src\PortableBootstrap.cs'))
}
foreach($taskName in $taskPrograms.Keys) {
    $taskSources=$taskPrograms[$taskName]
    & 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' /nologo /unsafe /optimize+ /platform:x86 /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$taskCopy\$taskName.exe" @taskRefs @taskSources *> (Join-Path $taskLogs ($taskName+'-build.txt'))
    if($LASTEXITCODE -ne 0){throw "Native probe compile failed: $taskName"}
    Copy-Item -LiteralPath (Join-Path $taskCopy 'Test.exe.config') -Destination (Join-Path $taskCopy ($taskName+'.exe.config'))
}
$taskOldPath=$env:PATH;$taskOldTemp=$env:TEMP;$taskOldTmp=$env:TMP
try {
    $env:PATH=(Join-Path $taskCopy 'Lib\Native')+';'+$taskOldPath
    $env:TEMP=Join-Path $taskCopy 'Data\Temp';$env:TMP=$env:TEMP
    foreach($taskName in $taskPrograms.Keys) {
        $taskInfo=New-Object Diagnostics.ProcessStartInfo
        $taskInfo.FileName=Join-Path $taskCopy ($taskName+'.exe')
        if($taskName -eq 'LiveVmMinuteProbe'){$taskInfo.Arguments=$SyncMode}
        $taskInfo.WorkingDirectory=$taskCopy
        $taskInfo.UseShellExecute=$false;$taskInfo.CreateNoWindow=$true;$taskInfo.WindowStyle='Hidden'
        $taskInfo.RedirectStandardOutput=$true;$taskInfo.RedirectStandardError=$true
        $taskProcess=New-Object Diagnostics.Process;$taskProcess.StartInfo=$taskInfo
        try {
            if(!$taskProcess.Start()){throw 'Native probe failed to start'}
            $taskStdout=$taskProcess.StandardOutput.ReadToEndAsync();$taskStderr=$taskProcess.StandardError.ReadToEndAsync()
            $taskTimer=[Diagnostics.Stopwatch]::StartNew();$taskTimeout=$false
            while(!$taskProcess.WaitForExit(1000)) {
                if($taskTimer.Elapsed.TotalSeconds -gt 100){$taskTimeout=$true;$taskProcess.Kill();break}
            }
            if(!$taskProcess.WaitForExit(5000)){throw 'Owned native child did not terminate'}
            [IO.File]::WriteAllText((Join-Path $taskLogs ($taskName+'.txt')),$taskStdout.Result)
            [IO.File]::WriteAllText((Join-Path $taskLogs ($taskName+'.err.txt')),$taskStderr.Result)
            Write-Output $taskStdout.Result
            if($taskTimeout -or $taskProcess.ExitCode -ne 0){throw "Native probe failed: $taskName; see preserved logs"}
        } finally {$taskProcess.Dispose()}
    }
} finally {$env:PATH=$taskOldPath;$env:TEMP=$taskOldTemp;$env:TMP=$taskOldTmp}
Write-Output 'Native tests complete. Interpret counters separately; no affected-user, latency, Windows7 or listening acceptance is implied.'
