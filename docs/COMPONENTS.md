# ZXMAK2-Redux 0.195 · Component notes / Компоненты

The emulator continues ZXMAK2 by Alex Makeev and contributors. See LICENSE.txt in the root. Third-party files have their own notices. Use the matching Source archive for source paths below.

В основе эмулятора лежит ZXMAK2 Алекса Макеева и соавторов. Основная лицензия находится в LICENSE.txt. У сторонних компонентов свои условия. Пути с префиксом src/ и tools/ относятся к архиву Source, пути с Docs/ — к распакованному эмулятору.

## Sources and acknowledgements / Исходники и авторы

| Component | Origin and notices / Происхождение и уведомления |
|---|---|
| ZipLib.dll | SharpZipLib sources in src/ZipLib. Mike Krueger and other contributors. See individual headers, including Checksums/Adler32.cs, for copyright, GPL v2 or later and the independent-module linking exception. |
| z80gdbserver | Copyright 2011 Alexander Tsidaev. GPL v3 or later. See src/ZXMAK2.Hardware.GdbServer. |
| FT display fonts | Joseph Gil, fntcol16. The source identifies the fonts as public domain. See the provenance in src/ZXMAK2.Hardware/TsConf/FtCp437.cs. |
| LX7 worker | See tools/Vdac4LX7 and Docs/Licenses/LICENSE-MIT-esp32sim.txt. |
| VDAC4 playback and 3D | Docs/VDAC4-Player.txt, Docs/VDAC4-3D-LICENSE-APACHE-2.0.txt and Docs/VDAC4-3D-LICENSE-DEMO3D.txt. The player bridge source bundle and build instructions are in src/VDAC4-Player. |
| NLayer | MIT, Mark Heath, Andrew Ward and contributors. See Docs/Licenses/NLayer.LICENSE.txt. |
| GeneralUser GS | See Docs/Licenses/GeneralUser-GS.LICENSE.txt. |
| OPL3, OPL4, OPN, MIDI and SAASound | See Docs/Licenses/ymfm-opl3.LICENSE.txt, ymfm-opl4.LICENSE.txt, omni-opn.LICENSE.txt, omni-midi.LICENSE.txt and Docs/ThirdParty/SAASound. |

## Windows libraries / Библиотеки Windows

For package identities and notices, see the [managed libraries index](Licenses/Managed/INDEX.md). The host uses Microsoft XNA Framework, Unity, Common Service Locator, log4net, FastColoredTextBox and DockPanel Suite. FFmpeg is an external dependency for [recording](Recording.txt) only.

Сведения о готовых библиотеках Windows собраны в [указателе](Licenses/Managed/INDEX.md). Для [записи](Recording.txt) установите совместимый FFmpeg отдельно.

## Firmware and diagnostics / Прошивки и диагностика

| Location / Расположение | Contents / Состав |
|---|---|
| ROMS.PAK | Machine firmware and other resources / ПЗУ машин и другие ресурсы |
| Resources/ROMs/ts-bios.rom | TS-BIOS for TS-Conf, included in Clean / Прошивка TS-Conf входит в Clean |
| Lib/Managed/ZXMAK2.Hardware.dll | Embedded firmware / Встроенные ПЗУ NeoGS-1.11.rom, ZX-MultiSound-GS-1.05b.rom |
| Test.exe | Embedded test snapshots / Встроенные снимки testOutFe.z80, testVideo.z80, zexall.sna |
| Lib/Native/Vdac4LX7.exe | LX7 worker for selected VDAC4 applications on x64 Windows / Модуль LX7 для совместимых программ VDAC4 под Windows x64 |

Clean does not include a demonstration SD card, guest applications for LX7, the optional MoonSound instrument ROM or the ZX-MultiSound Max GS ROM. Supply your own optional files. Check each component’s terms before redistribution.

В Clean нет демонстрационной SD, гостевых приложений LX7, дополнительного банка инструментов MoonSound и ПЗУ General Sound для ZX-MultiSound Max. При необходимости подключите собственные файлы. Условия распространения сторонних компонентов проверяются отдельно.
