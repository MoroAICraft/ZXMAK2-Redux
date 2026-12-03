$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach($id in 'native-metadata-final-Sound','native-metadata-final-Time','native-Time-control-baseline','native-Time-control-candidate'){
 $archives=@(Get-ChildItem "$task\probes\$id\runtime\Data\Logs\AudioDiagnostics" -Recurse -Filter '*.zip')
 if($archives.Count -ne 1){throw "Ambiguous private native report: $id"}
 $dest="$task\evidence\native-intervals\$id"
 if(Test-Path -LiteralPath $dest){throw 'Preserve existing evidence'}
 New-Item -ItemType Directory -Path $dest | Out-Null
 $z=[IO.Compression.ZipFile]::OpenRead($archives[0].FullName)
 try{
  foreach($name in 'Summary.txt','Samples.csv','Errors.txt'){
   $e=$z.GetEntry($name)
   if(-not $e){throw "Missing report entry: $name"}
   [IO.Compression.ZipFileExtensions]::ExtractToFile($e,(Join-Path $dest $name))
  }
 }finally{$z.Dispose()}
 Write-Output "Preserved exact native report entries: $id"
}
