param([string]$Name='source-diff')
$ErrorActionPreference='Stop'
$project='L:\MoroAICraft\ZXMAK2-Redux';$task="$project\tmp\audio-v106-20261202"
$parent="$project\tmp\audio-v105-20261126\source-r2"
if($Name -notmatch '^source-diff(-r[0-9]+)?$'){throw 'Invalid diff name'}
$out="$task\evidence\$Name";if(Test-Path $out){throw 'Preserve previous source diff'}
New-Item -ItemType Directory $out|Out-Null
$rows=@()
foreach($r in Import-Csv "$project\tmp\audio-v105-20261126\kit-r2\Verification\source-files.csv"){
 $new=Join-Path "$task\source" $r.File
 $sha=(Get-FileHash $new).Hash
 if($sha -eq $r.SHA256){continue}
 $rows+=[pscustomobject]@{File=$r.File;OldSHA256=$r.SHA256;NewSHA256=$sha}
 if([IO.Path]::GetExtension($new) -in @('.cs','.ps1','.resx','.txt')){
  $target=Join-Path $out ($r.File.Replace('/','_')+'.patch')
  & git -c core.quotepath=false diff --no-index -- (Join-Path $parent $r.File) $new | Out-File $target -Encoding UTF8
  if($LASTEXITCODE -gt 1){throw 'Diff failed'}
 }
}
$rows|Export-Csv "$out\changed-files.csv" -NoTypeInformation -Encoding UTF8
"Recorded $($rows.Count) changed parent files; added native source and probes are identified by final source-files.csv."
