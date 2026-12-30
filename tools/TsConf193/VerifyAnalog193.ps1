param(
 [Parameter(Mandatory)][string]$Repository,
 [Parameter(Mandatory)][string]$Clean,
 [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Repository).Path
$runtime=(Resolve-Path -LiteralPath $Clean).Path
$work=[IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $work) -or $work.StartsWith($runtime+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Use a new empty directory outside Clean.'}
if (!(Test-Path -LiteralPath "$runtime\Test.exe.config") -or (Test-Path -LiteralPath "$runtime\Data") -or (Test-Path -LiteralPath "$runtime\Config\active-machine.xml") -or (Get-ChildItem -LiteralPath $runtime -Force -Recurse -Attributes ReparsePoint)) {throw 'Use a never started Clean copy.'}
$cc="$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
$envPrev=$env:PATH
$rt=Join-Path $work 'Isolated'
New-Item $work -ItemType Directory|Out-Null
Copy-Item -LiteralPath $runtime -Destination $rt -Recurse
$refs=@(Get-ChildItem "$rt\Lib\Managed" -Filter 'ZXMAK2*.dll' | ForEach-Object {'/r:'+$_.FullName})
$probe=Get-Content "$root\tools\AudioV106\TapeFullLoadProbe.cs" -Encoding UTF8 -Raw
$extra=@'
            // Convert the harness data itself, no music and no external files. Round cumulative pulse positions.
            var periods=tape.Blocks.SelectMany(b=>Enumerable.Range(0,b.Count).Select(i=>b.GetPeriod(i,3500000))).ToArray();
            string format=args[2];int rate=44100;
            var runs=new List<int>();long end=0;
            foreach(int period in periods) {
                int count=(int)(Math.Round((end+period)*rate/3500000.0)-Math.Round(end*rate/3500000.0));
                if(count<1)throw new Exception("Unrepresentable pulse");
                runs.Add(count);end+=period;
            }
            using(var buf=new MemoryStream())using(var w=new BinaryWriter(buf)) {
                if(format=="WAV"){
                    int size=runs.Sum()+4;
                    w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));w.Write(size+36);w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);
                    w.Write((short)1);w.Write(rate);w.Write(rate);w.Write((short)1);w.Write((short)8);
                    w.Write(System.Text.Encoding.ASCII.GetBytes("data"));w.Write(size);
                    bool high=false;
                    foreach(int count in runs.Concat(new[]{4})){for(int i=0;i<count;i++)w.Write((byte)(high?240:16));high=!high;}
                }else if(format=="CSW"){
                    w.Write(System.Text.Encoding.ASCII.GetBytes("Compressed Square Wave"));w.Write((byte)26);w.Write((byte)2);w.Write((byte)1);
                    w.Write(rate);w.Write(runs.Count);w.Write((byte)1);w.Write(new byte[18]);
                    foreach(int width in runs){if(width<256)w.Write((byte)width);else{w.Write((byte)0);w.Write(width);}}
                }else throw new Exception("Expected WAV or CSW");
                buf.Position=0;
                machine.BusManager.LoadManager.GetSerializer("."+format.ToLowerInvariant()).Deserialize(buf);
                Console.WriteLine("FORMAT {0} rate={1} pulses={2} samples={3} blocks={4}",format,rate,runs.Count,runs.Sum(),tape.Blocks.Count);
            }
'@
$needle='machine.BusManager.LoadManager.GetSerializer(".tap").Deserialize(stream);'
if(!$probe.Contains($needle)){throw 'Unexpected TAP fixture'}
$probe=$probe.Replace('args.Length == 2','args.Length == 3').Replace($needle,$needle+[Environment]::NewLine+$extra).Replace('tape.Blocks.Count == 2','tape.Blocks.Count >= 2')
$probe|Set-Content "$work\Analog.cs" -Encoding UTF8
& $cc /nologo /optimize+ /platform:x86 /main:TapeFullLoadProbe /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$rt\Analog.exe" @refs "$work\Analog.cs" "$root\src\PortableBootstrap.cs"
if ($LASTEXITCODE){throw 'Compile error'}
Copy-Item "$rt\Test.exe.config" "$rt\Analog.exe.config"
$env:PATH="$rt\Lib\Native;"+$envPrev
Push-Location $rt
$errors=0
try {
 foreach ($profile in 'ZX Spectrum 48','ZX-Evo BSconf'){
  foreach ($format in 'WAV','CSW'){
   $log="$work\$profile-$format.log"
   & .\Analog.exe $profile $work $format *> $log
   if($LASTEXITCODE){$errors++}
   Get-Content $log |Select-String '^FORMAT|^PASS|^RESULT|Exception'
  }
 }
}finally{Pop-Location;$env:PATH=$envPrev}
if ($errors) {throw "$errors failed."}
