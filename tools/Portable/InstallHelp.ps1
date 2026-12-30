param([Parameter(Mandatory=$true)][string]$Runtime)
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath("$PSScriptRoot\..\..")
$Runtime=[IO.Path]::GetFullPath($Runtime)
if(!(Test-Path -LiteralPath "$Runtime\ZXMAK2.exe")){throw 'Choose a prepared disposable runtime with ZXMAK2.exe.'}
$help=Join-Path $Runtime 'Docs\Help'
New-Item -ItemType Directory -Path "$help\Legacy" -Force | Out-Null
Copy-Item -LiteralPath "$repo\docs\Help\index.html" -Destination "$help\index.html" -Force
foreach($name in @('HOTKEYS.md','JOYSTICKS.md','README-HELP.txt','Recording.txt','COMPONENTS.md','RELEASE_195.md')){
 Copy-Item -LiteralPath "$repo\docs\$name" -Destination "$Runtime\Docs\$name" -Force
}
$managedNotices=Join-Path $repo 'docs/Licenses/Managed'
if (!(Test-Path -LiteralPath "$managedNotices/INDEX.md" -PathType Leaf)) {
 throw 'Missing managed library notices in Source.'
}
$noticeDir=Join-Path $Runtime 'Docs/Licenses/Managed'
New-Item -ItemType Directory -Path $noticeDir -Force | Out-Null
Get-ChildItem -LiteralPath $managedNotices -File |
 Copy-Item -Destination $noticeDir -Force
# Historical author material is retained. The wrapper clearly separates it
# from current instructions and points back to the current manual.
$notice='<aside style="background:#fff1cb;color:#20252c;padding:12px;border:1px solid #aa7900;font:16px/1.5 sans-serif"><b>Historical documentation / Исторический материал.</b> Old paths and shortcuts may differ. Актуальные пути и клавиши: <a href="../index.html">ZXMAK2-Redux</a>.</aside>'
foreach($file in Get-ChildItem -LiteralPath "$repo\src\Help" -File){
 if($file.Extension -in @('.htm','.html')){
  $text=[IO.File]::ReadAllText($file.FullName)
  if($text -notmatch '(?i)<body[^>]*>'){throw "Missing historical body: $($file.Name)"}
  $text=([regex]'(?i)<body[^>]*>').Replace($text,('$0'+$notice),1)
  # Older pages without a charset would otherwise misread the Russian notice.
  if($text -notmatch '(?i)charset='){$text=$text.Replace('<head>', '<head><meta charset="utf-8">')}
  [IO.File]::WriteAllText((Join-Path "$help\Legacy" $file.Name),$text,[Text.UTF8Encoding]::new($false))
 }elseif($file.Extension -eq '.css'){
  Copy-Item -LiteralPath $file.FullName -Destination "$help\Legacy\$($file.Name)" -Force
 }
}
foreach($folder in @('Pics','Assembler code')){
 New-Item -ItemType Directory -Path "$help\Legacy\$folder" -Force | Out-Null
 Get-ChildItem -LiteralPath "$repo\src\Help\$folder" -File |
  Copy-Item -Destination "$help\Legacy\$folder" -Force
}
Write-Output "Installed current help and labeled historical references: $help"
