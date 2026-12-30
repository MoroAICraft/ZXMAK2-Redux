# Building ZXMAK2-Redux 0.195

Use the matching **Source and Clean** archives. Extract each into a new,
separate, writable directory. Rebuild replaces files in the disposable Clean
directory. Keep all user profiles, ROMs and media outside it. See the
[Russian instructions](../tools/LX7Reproduction/REBUILD_RU.txt) and
[user guide](Help/index.html).

Use Windows x64, PowerShell 7, Visual Studio 2022 Build Tools with MSBuild,
the .NET Framework 4.6.2 targeting pack, CorFlags (Windows SDK) and GNU
x64 rustc 1.101.0 with its linker. From the extracted source root run

```powershell
$ErrorActionPreference = 'Stop'
& .\tools\Vdac4LX7\Build.ps1 -OutputDir C:\Test\rust195
& .\tools\LX7Reproduction\Rebuild.ps1 -Version 195 -Runtime C:\Test\ZXMAK2-Redux-v195-Clean -Output C:\Test\managed195 -Worker C:\Test\rust195\Vdac4LX7.exe
```

Both output paths must be unused. If rustc is outside PATH, add
`-Rustc C:\path\to\rustc.exe` to the first command. Check for the x86
architecture test and the separate x64 worker PASS. Launch `ZXMAK2.exe`
from the rebuilt Clean folder. Clean starts in BaseConf. For TS-Conf, select
**ZX-Evo TS-Conf** in the machine list. See [Help](Help/index.html).
For SD boot, use your own card with `boot.$C` at its root.

This rebuild compiles the managed solution and the standalone Rust process.
It installs matching machine templates, ROMS.PAK, Help and the worker license.
The x86 host runs separately from the AMD64 worker. Clean includes the x86 diagnostic runner Test.exe with Test.exe.config. The normal distribution build uses src/ZXVM.sln and includes the three test snapshots embedded by the Test project. The optional src/ZXVM.Runtime.slnf filter opens only the application projects for development. The unused bootgs.rom is omitted. For distribution builds the compiler uses deterministic output without private PDB paths. If the optional Visual Studio FxCop rule sets are unavailable, the standalone build falls back to src/.targets/ZXMAK2.ruleset. Compiler
timestamps and module IDs can change between builds. Compare the issued
files with the kit inventory before rebuilding.

## Inputs supplied by Clean

- Prebuilt x86 libraries in `Lib/Native` are omni_midi, omni_opn, SAASound,
  vdac4_3d, vdac4_player, ymfm_opl3 and ymfm_opl4. This procedure does
  not recompile them or third-party assemblies in `Lib/Managed`.
- Keep the launcher configurations, static resources, `boot.zip`, the
  GeneralUser-GS bank and `Resources/ROMs/ts-bios.rom` from the matching
  Clean. This file is required for TS-Conf. The rebuild does not generate
  a TS-BIOS image. A source tree alone does not reproduce a portable kit.
- Supply optional MultiSound Max GS and YRW801-M data separately as described
  in [README](../README.md). Neither file is required for a clean boot.
  No personal SD card or game data is required for the rebuild.

## Rendering checks

The pixel shader is embedded. The application does not need a shader compiler. See [shader sources and hardware tests](../tools/TsConf191/README.md).

## Recording

The recorder uses the managed host and an external FFmpeg process at run time. FFmpeg is optional for emulation and is not included in the kits. See [runtime setup](Recording.txt) and [recorder tests](../tools/TsConf192/README.md). The reference tests use FFmpeg 7 and ffprobe from the same package.

## Tape timing and CD volume

In PowerShell 7 from the source root, set $clean to a freshly extracted Clean directory. Use a new output directory for each probe. Both scripts copy the runtime before testing.

```powershell
.\tools\TsConf193\VerifyMedia193.ps1 -Repository $PWD -Clean $clean -Output C:\Test\media193
.\tools\TsConf193\VerifyAnalog193.ps1 -Repository $PWD -Clean $clean -Output C:\Test\analog193
```

These checks use synthetic pulses and a generated loading fixture. They check WAV and CSW timings, ROM loading in Spectrum 48 and BaseConf, and the CD volume control. No physical CD or tape drive is involved.
