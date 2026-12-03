param([Parameter(Mandatory=$true)][string]$Path)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Path))
function U16([int]$p){[BitConverter]::ToUInt16($bytes,$p)}
function U32([int]$p){[BitConverter]::ToUInt32($bytes,$p)}
function Str([int]$p){$end=$p;while($end -lt $bytes.Length -and $bytes[$end]){$end++};[Text.Encoding]::ASCII.GetString($bytes,$p,$end-$p)}
$pe=U32 0x3c;$opt=$pe+24;$n=U16 ($pe+6);$section=$opt+(U16 ($pe+20))
if((U16 $opt) -ne 0x10b){throw 'This audit expects PE32'}
function Offset([uint32]$rva){
 for($s=0;$s -lt $n;$s++){$p=$section+$s*40;$va=U32 ($p+12);$size=[Math]::Max((U32 ($p+8)),(U32 ($p+16)));if($rva -ge $va -and $rva -lt ($va+$size)){return [int]((U32 ($p+20))+$rva-$va)}}
 if($rva -lt (U32 ($opt+60))){return [int]$rva};throw "Unmapped RVA $rva"
}
"FILE $Path"
"SHA256 $((Get-FileHash -LiteralPath $Path).Hash)"
'MACHINE={0:X4} OS={1}.{2} SUBSYSTEM={3}.{4}' -f (U16 ($pe+4)),(U16 ($opt+40)),(U16 ($opt+42)),(U16 ($opt+48)),(U16 ($opt+50))
$imports=U32 ($opt+104)
if($imports){$p=Offset $imports;while(U32 ($p+12)){
 $lib=Str (Offset (U32 ($p+12)));$thunk=U32 $p;if(!$thunk){$thunk=U32 ($p+16)};$q=Offset $thunk
 while($r=U32 $q){$name=if($r -band 0x80000000L){'ordinal:'+($r -band 0xffff)}else{Str ((Offset $r)+2)};"IMPORT $lib!$name";$q+=4};$p+=20
}}
$export=U32 ($opt+96)
if($export){$p=Offset $export;$count=U32 ($p+24);$names=Offset (U32 ($p+32));for($i=0;$i -lt $count;$i++){"EXPORT $(Str (Offset (U32 ($names+4*$i))))"}}
