# FrameRecorder reproducibility

Use an extracted test copy of ZXMAK2-Redux and a new folder for the probes. The commands below run the probes in isolation with the copy of ZXMAK2.Host.dll that you specify. The example uses PowerShell 7, .NET Framework 4, Python 3 and FFmpeg 7 with FFV1, FLAC, H.264 and AAC support. Select paths for your own tools. Keep existing files intact.

```powershell
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path .\tools\TsConf192).Path
$out = 'D:\Test\RecorderProbes'
$hostLib = 'D:\Test\ZXMAK2-Redux-v195-Clean\Lib\Managed\ZXMAK2.Host.dll'
$ffmpeg = 'D:\Tools\ffmpeg\bin\ffmpeg.exe'
$ffprobe = 'D:\Tools\ffmpeg\bin\ffprobe.exe'
$python = 'D:\Tools\Python\python.exe'
$csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Path $out | Out-Null
Copy-Item -LiteralPath $hostLib -Destination $out
foreach ($name in 'FrameRecorderProbe','CaptureLoad') {
    & $csc /nologo /target:exe /platform:x86 /optimize+ "/out:$out\$name.exe" "/r:$out\ZXMAK2.Host.dll" "$source\$name.cs"
    if ($LASTEXITCODE) {throw 'Probe build failed'}
}
& $python "$source\verify_recording.py" $ffmpeg $ffprobe "$out\FrameRecorderProbe.exe" "$out\clips" --long
if ($LASTEXITCODE) {throw 'Verification failed'}
& "$out\CaptureLoad.exe" $ffmpeg "$out\grid.mkv" 200
if ($LASTEXITCODE) {throw 'Load probe failed'}
& "$out\CaptureLoad.exe" $ffmpeg "$out\overload.mkv" 200 pressure
if ($LASTEXITCODE) {throw 'Expected queue overload'}
& "$out\CaptureLoad.exe" $ffprobe "$out\bad-encoder.mkv" 50 invalid
if ($LASTEXITCODE) {throw 'Expected failure from deliberately wrong encoder'}
```

The clips contain generated calibration patterns and a binary stereo test sequence. Do not monitor the synthetic test audio at high volume. The quick suite omits the minute and wide tests if you omit --long. MP4 with NVENC requested also exercises the software fallback when the hardware test fails. The software-only case selects libx264 or libopenh264. Expected errors for empty input, changed sample rate, existing files, overload and a failing external process should be reported gracefully. A slower machine can reach its recording limit, especially at 1080p FFV1. The metrics from CaptureLoad cover the producer-side hook and finalization, excluding the cost of the picture generator, FFmpeg and host display.

## WinForms integration probe

In another fresh writable copy of Clean with no recordings, saved recording preferences or test card, run the following from the runtime root. Keep the same variables as above. It verifies toolbar order, icons, tooltips and button, shortcut, indicator and settings interactions in a hidden window. A counter substitutes for the settings dialog when testing right-click. The probe creates five synthetic MKV recordings in Data\Recordings and writes Config\recording.xml in this disposable copy. It never uses the microphone or a mounted volume. Use a discoverable FFmpeg as described in Docs\Recording.txt, with ffprobe alongside it.

```powershell
$refs = @(Get-ChildItem 'Lib/Managed' -Filter 'ZXMAK2*.dll' -File | ForEach-Object { "/r:$($_.FullName)" })
& $csc /nologo /target:exe /platform:x86 /optimize+ /out:UiProbe.exe @refs "$source\UiProbe.cs"
if ($LASTEXITCODE) {throw 'UI probe compilation failed'}
Copy-Item -LiteralPath 'ZXMAK2.exe.config' -Destination 'UiProbe.exe.config'
& .\UiProbe.exe $ffmpeg
if ($LASTEXITCODE) {throw 'UI probe failed'}
```
