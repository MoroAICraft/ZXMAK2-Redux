param([string]$Name='reference-fast')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
Get-Content L:/MoroAICraft/_docs/WORK_RULES.md | Out-Null
Get-Content L:/MoroAICraft/_docs/workspace.json | Out-Null
Get-Content "$project\STATUS.md" -TotalCount 30 | Out-Null
& C:/Users/Moro/.local/bin/python3.12.exe L:/MoroAICraft/_tools/workspace_guard.py check ZXMAK2-Redux
if($LASTEXITCODE -ne 0){throw 'Guard failed'}
if($Name -notmatch '^[a-z0-9-]+$'){throw 'Invalid name'}
$dest="$task\build-saa-$Name"
if(Test-Path $dest){throw 'Preserve old build'}
$source="$task\reference-saa"
if((& git -C $source rev-parse HEAD) -ne '3d92322030d1e5627cbf8295bed1efc872bad6eb'){throw 'Reference revision changed'}
$msbuild=@(& 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe' -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe') | Select-Object -First 1
& $msbuild "$source\VS17\SAASound\SAASound.vcxproj" /t:Rebuild /p:Configuration=Release /p:Platform=Win32 /p:PlatformToolset=v143 "/p:SolutionDir=$source\VS17\" "/p:OutDir=$dest\" "/p:IntDir=$dest\obj\" /p:LinkTimeCodeGeneration=UseLinkTimeCodeGeneration /nologo *> "$task\evidence\build-saa-$Name.txt"
if($LASTEXITCODE -ne 0){throw 'Native reference build failed'}
Get-FileHash -LiteralPath "$dest\SAASound.dll"
