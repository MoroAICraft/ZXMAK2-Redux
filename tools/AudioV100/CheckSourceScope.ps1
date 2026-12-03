param(
 [Parameter(Mandatory=$true)][string]$Source,
 [string]$BaseArchive='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-diagnostics-099-20261111\base-c453f270.zip'
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$sourceRoot=[IO.Path]::GetFullPath($Source)
$zip=[IO.Compression.ZipFile]::OpenRead($BaseArchive)
$sha=[Security.Cryptography.SHA256]::Create()
$known=@{}
$changed=0
try {
 foreach($entry in $zip.Entries){
  if($entry.FullName.EndsWith('/')){continue}
  $relative=$entry.FullName
  $known[$relative]=$true
  $file=Join-Path $sourceRoot $relative
  if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Missing baseline file: $relative"}
  $stream=$entry.Open()
  try{$expected=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}finally{$stream.Dispose()}
  $actual=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
  if($actual -ne $expected){$changed++; "CHANGED $relative`n  BASE $expected`n  NOW  $actual"}
 }
 foreach($file in Get-ChildItem -LiteralPath $sourceRoot -Recurse -File){
  $relative=$file.FullName.Substring($sourceRoot.Length+1).Replace('\','/')
  if($relative -match '(^|/)(bin|obj|\.git)(/|$)'){continue}
  if(!$known.ContainsKey($relative)){"ADDED $relative  $((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)"}
 }
 "Changed existing files: $changed; all other baseline entries byte-identical to accepted git archive."
}finally{$sha.Dispose(); $zip.Dispose()}
