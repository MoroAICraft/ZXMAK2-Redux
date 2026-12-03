param([Parameter(Mandatory=$true)][string]$InputPack,
      [Parameter(Mandatory=$true)][string]$OutputDirectory,
      [Parameter(Mandatory=$true)][string]$Mhmt)
$ErrorActionPreference='Stop'
if((Get-FileHash $InputPack).Hash -ne 'D16605DD0352C1691C8F288929A34BF5D45284CC8F795D91A2D3CC687AF5B3DF'){throw 'Only exact v105 ROMS.PAK is supported'}
if(Test-Path $OutputDirectory){throw 'Use a new private output directory'}
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$input=[IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($InputPack))
try{[IO.Compression.ZipFileExtensions]::ExtractToFile($input.GetEntry('EVO/zxevo.rom'),"$OutputDirectory\before.rom")}finally{$input.Dispose()}
if((Get-FileHash "$OutputDirectory\before.rom").Hash -ne '03DD20E21BFC72FE87A523172C225E517CDEEFDF97C568A11FAEE4841856AA46'){throw 'ROM mismatch'}
$rom=[IO.File]::ReadAllBytes("$OutputDirectory\before.rom");$bank=26*0x4000;$start=0x10d
if([Text.Encoding]::ASCII.GetString($rom,$bank+0x3ff8,6) -ne 'MNMENU'){throw 'Menu signature mismatch'}
$length=0x3ff6-[BitConverter]::ToUInt16($rom,$bank+0x3ff6)-$start
$packed=New-Object byte[] $length;[Array]::Copy($rom,$bank+$start,$packed,0,$length)
[IO.File]::WriteAllBytes("$OutputDirectory\before.mlz",$packed)
& $Mhmt -mlz -d "$OutputDirectory\before.mlz" "$OutputDirectory\before.bin"
if($LASTEXITCODE -ne 0){throw 'Decompression failed'}
$plain=[IO.File]::ReadAllBytes("$OutputDirectory\before.bin")
foreach($prefix in @('BaseConf Emu','Boot Emu')){
 $old=($prefix+' (ZXMAK2-Fork)').PadRight(32);$next=($prefix+' (ZXMAK2-Redux)').PadRight(32)
 if($next.Length -ne 32){throw 'Label overflow'}
 $text=[Text.Encoding]::ASCII.GetString($plain);$index=$text.IndexOf($old,[StringComparison]::Ordinal)
 if($index -lt 0 -or $text.IndexOf($old,$index+1,[StringComparison]::Ordinal) -ge 0){throw 'Missing/ambiguous 32-byte slot'}
 [Array]::Copy([Text.Encoding]::ASCII.GetBytes($next),0,$plain,$index,32)
}
if(-not [Text.Encoding]::ASCII.GetString($plain).Contains('www.nedopc.com')){throw 'Credit missing'}
[IO.File]::WriteAllBytes("$OutputDirectory\after.bin",$plain)
& $Mhmt -mlz "$OutputDirectory\after.bin" "$OutputDirectory\after.mlz"
if($LASTEXITCODE -ne 0){throw 'Compression failed'}
& $Mhmt -mlz -d "$OutputDirectory\after.mlz" "$OutputDirectory\roundtrip.bin"
if($LASTEXITCODE -ne 0 -or (Get-FileHash "$OutputDirectory\after.bin").Hash -ne (Get-FileHash "$OutputDirectory\roundtrip.bin").Hash){throw 'Round-trip failed'}
$packed=[IO.File]::ReadAllBytes("$OutputDirectory\after.mlz")
if($packed.Length -gt 0x3ff6-$start){throw 'Menu overflow'}
for($i=$start;$i -lt 0x3ff6;$i++){$rom[$bank+$i]=255}
[Array]::Copy($packed,0,$rom,$bank+$start,$packed.Length)
[Array]::Copy([BitConverter]::GetBytes([uint16](0x3ff6-$start-$packed.Length)),0,$rom,$bank+0x3ff6,2)
[IO.File]::WriteAllBytes("$OutputDirectory\after.rom",$rom)
Copy-Item -LiteralPath $InputPack -Destination "$OutputDirectory\ROMS.PAK"
$zip=[IO.Compression.ZipFile]::Open("$OutputDirectory\ROMS.PAK",[IO.Compression.ZipArchiveMode]::Update)
try{
 # Replace only this entry in a NEW pack, never the input/installed pack.
 $zip.GetEntry('EVO/zxevo.rom').Delete()
 [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$OutputDirectory\after.rom",'EVO/zxevo.rom',[IO.Compression.CompressionLevel]::Optimal)|Out-Null
}finally{$zip.Dispose()}
Get-FileHash "$OutputDirectory\after.rom","$OutputDirectory\ROMS.PAK"
