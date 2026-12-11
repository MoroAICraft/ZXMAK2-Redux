# Building ZXMAK2-Redux 0.107

Clone tag `v0.107` or extract `ZXMAK2-Redux-0.107-Source.zip`. The
ZX-OmniSound snapshot is included; `git submodule update` is not required.

Use Windows, Visual Studio Build Tools 2022 (or compatible MSBuild) with the
.NET desktop build tools and the .NET Framework 4.6.2 targeting pack.
The emulator uses x86 native libraries even on 64-bit Windows.

From the repository root:

```powershell
powershell -NoProfile -File tools/Build.ps1 -Output C:\Build\ZXMAK2-Redux-0.107
```

The script locates MSBuild through vswhere. You may pass `-MSBuild` explicitly.
Choose a new writable output directory. Without `-Output`, the output goes to
`artifacts/managed`. This output is not a complete
portable distribution: run the release ZIP for the full Config/Resources/ROM
layout. Do not copy a new DLL into an unrelated installed version.

Native source and notices are included under `src/Libraries` and
`src/ZX-OmniSound/native`; bundled native DLLs are used by the managed build.
Individual native rebuilds use their own toolchains/instructions.
The historical solution can report two missing code-analysis ruleset warnings;
these do not prevent the managed build.

## Rebuilding the SAA library inherited from 0.106

No native library or audio algorithm changed in 0.107. The following recipe
is retained from 0.106; it is not required for this tape-control update.

Source, a scalar reference and retained licenses: `src/Libraries/SAASound`.
Use **Zig 0.15.2**:

```powershell
powershell -NoProfile -File src/Libraries/SAASound/Build.ps1 -Zig C:\Tools\zig-0.15.2\zig.exe -Output C:\Build\SAA-0.106
```

The script selects `x86-windows.win7-gnu`, `-O2`, without fast-math or a
host-specific CPU target. Add `-Scalar` for the control implementation.
The emulator still requests 64x oversampling. Retain the BSD/minIni/toolchain
notices in binary distributions. This DLL preserves the C interface used by
ZXMAK2, not arbitrary compiler-specific C++ factory APIs. Windows 7 target/import
checks do not constitute a real Windows 7 runtime test. The other inherited
native dependencies were not all rebuilt in the v106 test cycle.

## Source identity and tests

The uploaded Source ZIP is the exact verified v107 Tape TEST snapshot, SHA256:
`64AA018C728560CBF874A444428D79F145B7AA355528F0520DBE08960A6D37D8`.
It was independently rebuilt and checked before publication. The repository has
the same source with updated public documentation; older FFmpeg distribution
dependencies already tracked in the repository remain.

`tools/TapeV107` contains tape state, menu/ROM and regression probes. The original
suite checked 51 state/UI/persistence/geometry cases, all four Quick/Auto modes
and repeat loading. `tools/AudioV106` retains the exact PCM/state, boundary and
guest-control probes from the parent audio update.
Some orchestration scripts reference the original private test workspace and
fixtures. Adjust paths for a new disposable test workspace; do not run them
against working media. Music, NedoOS, OmniPlayer and external MoonSound instrument
ROMs are not included. Historical TEST labels in the verified snapshot remain.
Managed DLLs go in `Lib/Managed`, native DLLs in `Lib/Native`; EXEs, configs,
`ROMS.PAK` and `boot.zip` remain at the portable runtime root.

## По-русски

Скачайте исходники 0.107 или клонируйте тег `v0.107`. ZX-OmniSound уже включён:
доступ к дискам разработчика и отдельному репозиторию не требуется.
Нужны Windows, MSBuild/Visual Studio Build Tools с инструментами .NET desktop
и targeting pack .NET Framework 4.6.2. Команда выше собирает управляемую часть
в указанный новый каталог; готовый переносимый комплект берите из Releases.
Исходники native-библиотек и их лицензии также включены, но их отдельная
пересборка требует соответствующих инструментов. Исторические инструкции
в остальных каталогах описывают прежние этапы, а не текущий порядок сборки.

В 0.107 native-библиотеки и алгоритмы звука не менялись. Для отдельной
пересборки SAASound из 0.106 используйте Zig 0.15.2 и вторую команду.
Компилятор для обычного запуска не нужен. Source ZIP сохранён без изменения
проверенного снимка v107; в репозитории обновлены публичные инструкции и описание
выпуска. Проверки ленты и сохранённые результаты звука: [примечания](releases/0.107.md).
