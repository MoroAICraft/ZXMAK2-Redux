$ErrorActionPreference='Stop'
$task='L:\MoroAICraft\ZXMAK2-Redux\tmp\audio-v105-20261126'
$inputs=@{
 pt3='L:\Work_two\ZX\ZX_IMG\flash_pentevo\Samples\AY-3-8910\Speccy2.pt3'
 saa='L:\Work_two\ZX\ZX_IMG\flash_pentevo\TESTING_PLAYER\SAA_Music\MUSIC006.SAA'
}
$rows=@()
foreach($kind in $inputs.Keys){
 $original=$inputs[$kind];$root="$task\fixtures\$kind"
 if(Test-Path -LiteralPath $root){throw 'Preserve existing fixture'}
 $before=(Get-FileHash -LiteralPath $original).Hash
 New-Item -ItemType Directory -Path $root | Out-Null
 foreach($name in 'bin','ini','sd_boot.$C','AUTOBOOT.INI'){
  Copy-Item -LiteralPath "$task\fixtures\mod\$name" -Destination "$root\$name" -Recurse
 }
 $copy="$root\zzztrack.$kind"
 Copy-Item -LiteralPath $original -Destination $copy
 if((Get-FileHash -LiteralPath $copy).Hash -ne $before -or (Get-FileHash -LiteralPath $original).Hash -ne $before){throw 'Input changed'}
 $rows+=[pscustomobject]@{Kind=$kind;Original=$original;Copy=$copy;SHA256=$before}
}
$rows|Export-Csv -LiteralPath "$task\evidence\additional-fixtures.csv" -NoTypeInformation -Encoding UTF8
