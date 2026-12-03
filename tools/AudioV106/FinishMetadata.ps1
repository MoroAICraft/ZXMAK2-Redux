$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md|Out-Null
$ws=Get-Content L:/MoroAICraft/_docs/workspace.json -Raw|ConvertFrom-Json
Get-Content "$project\AGENTS.md"|Out-Null
Get-Content "$project\STATUS.md" -TotalCount 80|Out-Null
if($ws.projects.'ZXMAK2-Redux'.active -ne $project){throw 'Workspace mismatch'}
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if(Get-Process ZXMAK2 -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq "$task\gui-test\ZXMAK2.exe"}){throw 'Finish ordinary GUI run before building'}
$source="$task\source";$runtime="$task\candidate\release";$build="$task\build-final3"
if(Test-Path $build){throw 'Preserve previous build'}
$changed=@()
foreach($r in Import-Csv "$task\evidence\source-diff\changed-files.csv"){
 if((Get-FileHash (Join-Path $source $r.File)).Hash -ne $r.NewSHA256){$changed+=$r.File}
}
if($changed.Count -ne 1 -or $changed[0] -ne 'src/ZXMAK2.Host.WinForms/Services/AudioDiagnosticReport.cs'){throw 'Unexpected post-GUI production source delta'}
& "$source\tools\Build.ps1" -Output $build *> "$task\evidence\build-final3.txt"
if(-not $?){throw 'Final metadata build failed'}
# Only the report provenance literal changed after the ordinary music run.
# Leave all tested core/host/native binaries intact; independent source rebuild
# later validates the complete build rather than relying on this selective copy.
$target="$runtime\Lib\Managed\ZXMAK2.Host.WinForms.dll"
$before=(Get-FileHash $target).Hash
Copy-Item "$build\ZXMAK2.Host.WinForms.dll" $target
$after=(Get-FileHash $target).Hash
& "$source\tools\AudioV101\CheckRuntimeArchitecture.ps1" -Runtime $runtime *> "$task\evidence\architecture-final3.txt"
if(-not $?){throw 'Final architecture failed'}
& "$project\tools\AudioV106\AuditChanges.ps1" *> "$task\evidence\source-audit-final3.txt"
if(-not $?){throw 'Final source allowlist failed'}
& "$project\tools\AudioV106\SaveSourceDiff.ps1" -Name source-diff-r2
@('PASS provenance-only source change, managed rebuild and x86/source gates.',
 "GUI WinForms SHA256: $before", "Final WinForms SHA256: $after",
 'All other candidate binaries left unchanged; GUI report is intentionally preserved with old Parent label.',
 'Final independent archive rebuild and report tests still required.')|Set-Content "$task\evidence\metadata-only-final3.txt" -Encoding UTF8
