# ZXMAK2-Redux 0.195

**[Скачать для Windows · Download Clean](https://github.com/MoroAICraft/ZXMAK2-Redux/releases/download/v0.195/ZXMAK2-Redux-0.195-Clean.zip)** · [Исходники · Source](https://github.com/MoroAICraft/ZXMAK2-Redux/releases/download/v0.195/ZXMAK2-Redux-0.195-Source.zip) · [Скриншоты · Screenshots](#screenshots--скриншоты)

## По-русски

**ZXMAK2-Redux** эмулирует ZX Evolution на Windows. У **BaseConf** и **TS-Conf** свои настройки BIOS, звуковых плат и дисков.

- **Папка как SD-карта.** Выберите **SD → Mount folder as SD** и откройте обычную папку Windows. Образ создавать не нужно. Нажмите **Save**, чтобы записать изменения в ту же папку, или сохраните сеанс как образ SD.
- **Audio CD с физического привода.** Выберите CD/DVD-привод компьютера. Громкость Audio CD регулируется отдельно. В обеих машинах CDPlay можно открыть из OmniPlayer или запустить отдельно. В BaseConf это переработанный CDPlay для NedoOS (`cdplay`), в TS-Conf — `CDPLAY.SPG` для Wild Commander. Для привода в TS-Conf выберите **Standard IDE**. VDAC2 и VDAC4 занимают тот же разъём.
- **Графика и сеть.** В TS-Conf доступны сеть ZiFi и видеомодули VDAC2 и VDAC4 с матричными преобразованиями FT812. На VDAC4 также работают 3D и отдельные приложения ESP.
- **Звук.** Выбирайте платы ZXBUS, включая NeoGS, TurboSound FM Pro, MultiSound Max и MoonSound. Виртуальная OmniSound объединяет возможности нескольких плат в одном слоте.
- **Носители и управление.** Подключайте образы HDD, перетаскивайте TRD, SCL и SNA в окно эмулятора, настраивайте Kempston Mouse и назначайте кнопкам геймпада клавиши Spectrum.
- **Запись.** Красная кнопка **R** или **Ctrl+F9** запускает запись видео со звуком до 1080p. Выберите MKV без потерь (FFV1 + FLAC) или MP4 (H.264 + AAC). WAV или FLAC можно записать отдельно или одновременно с видео. Для записи нужен [FFmpeg](https://ffmpeg.org/download.html).

Распакуйте **Clean** в новую папку и запустите `ZXMAK2.exe`. Для TS-Conf выберите **Machines → ZX-Evo TS-Conf → Switch**. Для загрузки с SD подготовьте свою загрузочную папку или образ. Плееры устанавливаются отдельно.

## English

**ZXMAK2-Redux** emulates ZX Evolution on Windows. **BaseConf** and **TS-Conf** each keep their own BIOS settings, sound cards and drives.

- **Use a folder as an SD card.** Choose **SD → Mount folder as SD** and select a Windows folder. No disk image is needed. Click **Save** to write changes back to the folder. You can also save the session as an SD image.
- **Play audio CDs from a physical drive.** Connect your PC’s CD/DVD drive and adjust CD volume independently. On both machines, you can open CDPlay from OmniPlayer or run it on its own. BaseConf uses a reworked version of CDPlay for NedoOS (`cdplay`). On TS-Conf, launch `CDPLAY.SPG` from Wild Commander. Select **Standard IDE** for the drive on TS-Conf. VDAC2 and VDAC4 share that connector.
- **Graphics and networking.** TS-Conf supports ZiFi networking and FT812 matrix transforms on VDAC2 and VDAC4. VDAC4 also supports 3D graphics and selected ESP applications.
- **Sound.** Choose from ZXBUS cards including NeoGS, TurboSound FM Pro, MultiSound Max and MoonSound. The virtual OmniSound card combines features from several boards in one slot.
- **Storage and controls.** Mount HDD images, drag TRD, SCL and SNA files into the emulator, configure a Kempston Mouse and map gamepad buttons to Spectrum keys.
- **Recording.** Click the red **R** or press **Ctrl+F9** to record video with sound at up to 1080p. Choose lossless MKV (FFV1 + FLAC) or MP4 (H.264 + AAC). Save WAV or FLAC audio on its own or alongside the video. Recording requires [FFmpeg](https://ffmpeg.org/download.html).

Extract **Clean** to a new folder and run `ZXMAK2.exe`. To switch to TS-Conf, select **Machines → ZX-Evo TS-Conf → Switch**. To boot from SD, mount your own bootable folder or image. Install the players separately.

Windows · .NET Framework 4.6.2+ · DirectX 9 · LX7 — Windows x64

[Сборка · Building](docs/BUILDING.md) · [Запись · Recording](docs/Recording.txt) · [Компоненты · Components](docs/COMPONENTS.md)

## Screenshots / Скриншоты

<table>
<tr>
<td><img src="docs/images/screenshots/Screenshot_0001.png" alt="ZXMAK2 screenshot 0001" width="480"></td>
<td><img src="docs/images/screenshots/Screenshot_0006.png" alt="ZXMAK2 screenshot 0006" width="480"></td>
</tr>
<tr>
<td><img src="docs/images/screenshots/Screenshot_0007.png" alt="ZXMAK2 screenshot 0007" width="480"></td>
<td><img src="docs/images/screenshots/Screenshot_0008.png" alt="ZXMAK2 screenshot 0008" width="480"></td>
</tr>
<tr>
<td><img src="docs/images/screenshots/Screenshot_0010.png" alt="ZXMAK2 screenshot 0010" width="480"></td>
<td><img src="docs/images/screenshots/Screenshot_0011.png" alt="ZXMAK2 screenshot 0011" width="480"></td>
</tr>
<tr>
<td><img src="docs/images/screenshots/Screenshot_0012.png" alt="ZXMAK2 screenshot 0012" width="480"></td>
<td><img src="docs/images/screenshots/Screenshot_0015.png" alt="ZXMAK2 screenshot 0015" width="480"></td>
</tr>
<tr>
<td><img src="docs/images/screenshots/Screenshot_0017.png" alt="ZXMAK2 screenshot 0017" width="480"></td>
<td><img src="docs/images/screenshots/Screenshot_0019.png" alt="ZXMAK2 screenshot 0019" width="480"></td>
</tr>
<tr>
<td><img src="docs/images/screenshots/Screenshot_0021.png" alt="ZXMAK2 screenshot 0021" width="480"></td>
<td><img src="docs/images/screenshots/Screenshot_0023.png" alt="ZXMAK2 screenshot 0023" width="480"></td>
</tr>
</table>

Based on [ZXMAK2](https://github.com/zxmak/ZXMAK2) by Alex Makeev · [GNU GPL v3](LICENSE.txt)
