# VDAC4 LX7 application worker

The x86 emulator starts `Lib/Native/Vdac4LX7.exe` on 64-bit Windows for three audited applications. Each requires a matching module name and SHA-256 digest.

| Application | Input |
|---|---|
| BOING 1.1 | BOING.SPG on the guest SD |
| ROOMTEST 0.4 | ROOMTEST.SPG on the guest SD |
| Doom 1.4.5 | Supply `_DOOM.SPG`, `DOOM.ELF` and `DOOM1.WAD` together on the guest SD. |

Clean ships without a bootable card. DEMO3D.SPG exercises a separate 3D model. VIDEO and the media player also run independently of this worker.

## Build and compatibility

This directory targets rustc 1.101.0 on x86_64-pc-windows-gnu. From the repository root run `./tools/Vdac4LX7/Build.ps1 -OutputDir C:/Temp/LxBuild` and place Vdac4LX7.exe in Lib/Native beside the other native dependencies. The main executable remains x86. Windows x64 is needed for this experimental worker. Windows 7 compatibility has not been tested.

The CPU and bus sources in xtensa-lx7/src and emu-core/src come from [esp32sim 60e94fc](https://github.com/mikroverk/esp32sim/tree/60e94fc398c7435fa393fff00d0f5fc1f31202f5). See LICENSE-MIT-esp32sim.txt. The pinned Windows build runs the instruction interpreter. No Cargo registry, installation of a firmware, game data, or on-demand downloads are required to run the binary.

This is an experimental partial application runtime for the VDAC4 SDK. Its first verified application is the official BOING 1.1 from [VDAC4 3a0ab77](https://github.com/andrewinsidelazarev/VDAC4/tree/3a0ab7748019e22dc27335eadaadd02c1434451e/demo/boing). The second verified application is [ROOMTEST 0.4](https://github.com/andrewinsidelazarev/VDAC4/tree/3a0ab7748019e22dc27335eadaadd02c1434451e/demo/WALL-E). The helper loads ELF sections in emulated RAM, binds imports eagerly, runs the descriptor and task entry points, and translates calls at firmware boundaries. Host addresses are never supplied to an ELF. All resources are owned by one session and freed together. Tasks yield on wait or delay. The extended mode also slices long runs outside mutexes. Float imports use host math. FT swap timing and the 22,050 Hz PCM queue are virtual. No general firmware image, USB, network, guest access to host files, real dual-core scheduling or arbitrary module support is provided. Do not expose this development tool as a service for untrusted input.

## Binary protocol

Use the inherited standard streams and little-endian fields. Start with a u32 byte count, a zero-padded 12 byte filename and the exact ELF bytes. The worker replies with a u32 length, application name and version (each NUL terminated), then the first output batch at guest time zero. Send byte 1 for the next 20 ms. Each batch starts with the lengths in bytes of video and PCM, followed by both streams. A video record contains milliseconds, address, byte length (three u32s) and raw FT write data. A PCM record contains milliseconds and stereo frame count (two u32s) followed by float32 L/R pairs. Send byte 0 for an orderly stop and expect STOP. Invalid, stalled or unsupported sessions are terminated and the output is discarded. The optional --probe traces first firmware calls and yields the partial BOING bitmap for a differential test.

ROOMTEST starts with an empty batch and no PCM. After the Tang slot has opened, each type 1 request may produce intermediate read barriers. A barrier carries the pending video byte count and 0xffffffff instead of an audio size, followed by the virtual millisecond, FT address and buffered video writes. Apply writes in order, advance the existing FT812 model to the read time and return one little-endian u32. The final normal batch completes that request. Only the machine thread accesses FT812 and the BL616 renderer. Frame rate in the guest reflects the virtual clock and scan deadlines. The native bridge lacks a BL616 timer, so the BL616 time is zero.

Between complete batches a type 2 request carries the three payload bytes from a Z80 command 0xe0. The worker calls the ELF command handler. Its reply is a code byte (0xf1) and a one-byte acceptance flag. Mutex ownership is checked at service boundaries. The guest uses no delay in a critical section. Integer formatting covers the word-aligned subset used by this image. Neither input nor render commands are synthesized from a scene description in the host.

Run `python tools/Vdac4LX7/check.py PATH_TO_EXE PATH_TO_VERIFIED_BOING_ELF` for a standalone comparison with the QEMU wall digest, playback, stop and input validation. The separate emulator test starts from BOING.SPG including its bundled ELF.

## Extended SDK mode

The third audited image is DOOM.ELF 1.4.5, SHA-256
`dce200de6edd77176c059a84b5710b89bb634c7206ccb520f6a5225528709849`.
See [the matching SDK consumer](https://github.com/andrewinsidelazarev/DOOM-VDAC4/tree/12738e77bd3fd76ef87636abe8bedbeb4d6bef8b).
The application and its data are external inputs. Its Z80 loader, still running inside the TS-Conf machine, owns file operations and uses SD-ZC. The interpreter gets bytes via callback packets. It has no host filesystem API. Use a disposable copy of the input directory for saves and settings.

For this mode only, each complete batch ends with a u32 byte count followed by that many bytes of SDK reply/event records. Each record consists of a code byte, a u16 byte count and the payload. Intermediate FT read barriers do not include records. PCM frame count zero opens or flushes a stereo stream with the sample rate in the first field. The initial batch is empty. The Z80 retains FT access during file selection. Handover happens at the first ELF transfer. A type 3 request between batches carries a command byte, u16 length and at most 8200 bytes (including an optional media prefix). Its response contains just the length-prefixed records. Events from task execution are drained after the next completed batch. Failed callbacks with no reply are reported back as unsupported. No generated game code or WAD parser runs in the host.

Only the observed subset of the SDK is modelled. This includes an 8 MiB emulated external heap, one saved non-local jump per task, private register-window spill records, binary signals and nonblocking critical sections. No task may sleep holding a mutex. Long-running jobs yield after about 150k instructions per millisecond outside critical sections. This is a scheduling limit and does not model hardware clock speed. The cache-ready query returns false with no USB storage attached. The Tang coprocessor dialect already uses B0 for a longer image command, so the application's three-word capability probe times out and it selects its own software renderer. This preserves commands split across FIFO writes. Textured BL616 commands and hardware timing remain unverified.

Pass two extra local paths to `check.py` after the BOING ELF, first ROOMTEST.ELF and then DOOM.ELF, for packet and early stop checks.
