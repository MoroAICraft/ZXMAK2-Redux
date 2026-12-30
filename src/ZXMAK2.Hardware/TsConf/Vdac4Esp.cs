using System;
using System.Collections.Generic;

namespace ZXMAK2.Hardware.TsConf
{
    // VDAC4 ESP32-S3. SPI Slave HD shared buffer, link v3 with block DMA and the
    // ZiFi. Only the opt-in network backend uses host time and worker threads.
    internal sealed partial class Vdac4Esp
    {
        private const int Window = 60, Chunk = 54, Header = 5;
        private const int InputSize = 16384, OutputSize = 4096;
        private const long Timeout = 500L * 28000;
        private const int Session = 0x80, Drop = 1, Bulk = 2;
        private const int Put = 4, Done = 8, Media = 16, Block = 512;
        private const int MediaMax = 8192, MediaPrefixMax = 8;
        private readonly byte[] mediaPrefix = new byte[MediaPrefixMax];
        private int mediaPrefixLength;
        private bool DoomApp { get { return active != null && active.Name == "DOOM.ELF" && owner.LxActive; } }
        private int mediaLength;
        private uint mediaOffset;
        private byte mediaCommand;
        private int DmaSize { get { return mediaLength == 0 ? Block : (mediaLength+Block-1)&~(Block-1); } }
        private const byte More = 1, Send = 2, Stale = 4, BadEcho = 8;
        private const byte PutReady = 16, PutOk = 32, PutBad = 64, PutCapable = 128;
        // A staged transfer does not commit until the separate RD/WR_DONE.
        private readonly byte[] outbound = new byte[Block];
        private readonly byte[] incoming = new byte[MediaMax + MediaPrefixMax];
        private bool posted, outstanding, echoGood, gaveUp, putArmed, putGood;
        private bool readComplete, writeComplete;
        private int retries, remaining, putXor;
        private const byte Sync = 0x5a;
        private readonly byte[] shared = new byte[64];
        private readonly byte[] previous = new byte[Window];
        private readonly byte[] frame = new byte[1024 + 5];
        private readonly Queue<byte> input = new Queue<byte>(InputSize);
        private readonly Queue<byte> output = new Queue<byte>(OutputSize);
        private int operation, address, phase, written, previousLength;
        private int size, expected;
        private long lastByte;

        private readonly Vdac4 owner;
        private readonly byte[] response = new byte[1024];
        private byte lastStep;
        private string error = "";
        private uint turns, repeats, badRequests, sentBlocks, badCopies, receivedBlocks, rejectedBlocks;
        internal byte Token { get { return shared[63]; } }

        internal Vdac4Esp(Vdac4 board, byte token)
        {
            owner = board;
            shared[60] = 0x5a;
            shared[61] = 0xd7;
            shared[62] = 3;
            shared[63] = token;
        }

        internal void Begin()
        {
            // Some guests only poll the state byte while waiting for an
            // asynchronous result. Publish it before latching this transaction.
            if (netPending != 0 && PollNetwork()) shared[60] = 0xa5;
            phase = written = 0;
            operation = address = -1;
        }

        internal byte Exchange(byte value)
        {
            // Command, address, dummy, data. Vdac4 owns the single-byte
            // shift register that is also visible to the TS DMA engine.
            if (phase == 0)
            {
                operation = value;
                if (operation == 3) writeComplete = putGood = false;
                if (operation == 4) readComplete = false;
                phase++;
            }
            else if (phase == 1) { address = value; phase++; }
            else if (phase == 2) phase++;
            else if (probeAction != 0 && (operation == 3 || operation == 4))
                return ProbeByte(value);
            else if (operation == 4 && posted)
            {
                // One last clock shifts out the final data byte.
                if (written < Block) return outbound[written++];
            }
            else if (operation == 3 && (putArmed || (outstanding && !posted && remaining == 0)))
            {
                int expectedWrite = putArmed ? DmaSize : Block;
                if (written < expectedWrite) incoming[written++] = value;
                else written = expectedWrite + 1;
            }
            else if (operation == 2 && address < shared.Length) return shared[address++];
            else if (operation == 1 && address == 0)
            {
                if (written < Window) shared[written++] = value;
                else written = Window + 1; // reject, never wrap into the state word
            }
            return 0xff;
        }

        internal void End(long clock)
        {
            if (probeAction != 0 && (operation == 3 || operation == 4 || operation == 7 || operation == 8))
            {
                EndProbeTransfer();
                return;
            }
            if (operation == 4) { readComplete = posted && written == Block; return; }
            if (operation == 3) { writeComplete = written == (putArmed ? DmaSize : Block); return; }
            if (operation == 8 && readComplete)
            {
                posted = readComplete = false;
                return;
            }
            if (operation == 7 && writeComplete)
            {
                writeComplete = false;
                if (putArmed)
                {
                    if (mediaLength != 0) { putGood = true; return; }
                    int check = putXor;
                    for (int i = 0; i < Block; i++) check ^= incoming[i];
                    putGood = check == 0;
                }
                else if (outstanding && !posted)
                {
                    echoGood = true;
                    for (int i = 0; i < Block; i++)
                        if (outbound[i] != incoming[i]) { echoGood = false; break; }
                }
                return;
            }
            // Only a whole WRBUF starting at zero can ring the doorbell.
            // Never use the tail of an earlier request to complete a short one.
            if (written < 6 || written > Window || shared[0] != 0xc3 ||
                shared[3] + 6 != written || Checksum(shared, written - 1) != shared[written - 1])
            {
                if (written > 0) badRequests++;
                return;
            }

            int flags = shared[2];
            if ((flags & Session) == 0 && previousLength != 0 && previous[1] == shared[1])
            {
                repeats++;
                Array.Copy(previous, shared, previousLength);
                return;
            }
            if ((flags & ~(Session | Drop | Bulk | Put | Done | Media | SectorRequest)) != 0) return;
            bool media = (flags & Media) != 0;
            bool fetch = (flags & SectorRequest) != 0 && (flags & (Media|Put|Done)) == 0;
            if ((flags & (Session|Drop)) != 0 || (!fetch && shared[3] != 0)) CancelSectors();
            else if (!fetch && sectorOut) DiscardSector();
            turns++;
            byte status = PutCapable;
            if ((flags & Session) != 0)
            {
                mediaLength = 0;
                writeResult = Ok;
                gaveUp = putArmed = putGood = writeComplete = false;
            }
            if ((flags & Drop) != 0)
            {
                if (netPending != 0) CloseNetwork();
                output.Clear();
                sectorCount = 0;
                // A previously posted DMA buffer is still on the wire. The
                // next reader has to drain it, without echoing stale bytes.
                outstanding = echoGood = false;
                remaining = 0;
            }
            int staged = 0;
            byte stagedCommand = mediaCommand;
            uint stagedOffset = mediaOffset;
            if ((flags & Done) != 0)
            {
                if (putArmed && putGood && (mediaLength == 0 ? InputSize-input.Count >= Block :
                    CanCommitMedia(mediaCommand)))
                {
                    if (mediaLength != 0)
                    {
                        staged = mediaLength;
                        if (stagedCommand == 0x71)
                        {
                            // Capture the control bytes before this turn can arm the next
                            // DMA packet. Exclude padding, leave length and XOR to the ELF.
                            Buffer.BlockCopy(incoming,0,incoming,mediaPrefixLength,staged);
                            Buffer.BlockCopy(mediaPrefix,0,incoming,0,mediaPrefixLength);
                            staged += mediaPrefixLength;
                        }
                    }
                    else for (int i = 0; i < Block; i++) input.Enqueue(incoming[i]);
                    status |= PutOk;
                    receivedBlocks++;
                }
                else { status |= PutBad; rejectedBlocks++; }
                mediaLength = 0;
                putArmed = putGood = writeComplete = false;
            }
            int accepted = media ? shared[3] : Math.Min((int)shared[3], InputSize - input.Count);
            if (!media) for (int i = 0; i < accepted; i++) input.Enqueue(shared[Header + i]);
            int room = Math.Min(Chunk, (int)shared[4]);
            if (media)
            {
                room = 0;
                if (ArmMedia(accepted)) status |= PutReady;
            }
            else if ((flags & Put) != 0 && probeAction == 0)
            {
                room = 0; // byte 4 contains XOR
                if (InputSize - input.Count >= Block)
                {
                    mediaLength = 0;
                    putArmed = true;
                    putGood = writeComplete = false;
                    putXor = shared[4];
                    status |= PutReady;
                }
            }

            // The link returns bytes already queued BEFORE servicing this turn.
            if (fetch)
            {
                room = 0;
                status |= putArmed || probeAction != 0 ? Stale : PrepareSector();
            }
            else if ((flags & Bulk) != 0 && !putArmed && probeAction == 0) status |= PrepareBlock();
            else if (echoGood) outstanding = echoGood = false;
            int sent = 0;
            if ((status & Send) == 0)
            {
                if (remaining > 0)
                {
                    sent = Math.Min(room, remaining);
                    Array.Copy(outbound, Block - remaining, previous, Header, sent);
                    remaining -= sent;
                    if (remaining == 0) outstanding = false;
                }
                else if (!outstanding)
                {
                    sent = Math.Min(output.Count, room);
                    for (int i = 0; i < sent; i++) previous[Header + i] = output.Dequeue();
                }
            }
            previous[0] = 0x3c;
            previous[1] = shared[1];
            if (output.Count != 0 || outstanding) status |= More;
            previous[2] = status;
            previous[3] = (byte)sent;
            previous[4] = (byte)accepted;
            previous[Header + sent] = Checksum(previous, Header + sent);
            previousLength = sent + 6;
            Array.Copy(previous, shared, previousLength);
            if (staged != 0) CommitMedia(stagedCommand,staged,stagedOffset);
            Service(clock);
            shared[60] = (byte)(output.Count == 0 && !outstanding ? 0x5a : 0xa5);
        }

        // SPI link v2+ media. DMA is padded up to a sector. WR_DONE seals
        // the buffer and PUT_DONE commits it exactly once (including retries).
        private bool CanCommitMedia(byte command)
        {
            return probeAction == 0 && !outstanding && size == 0 && input.Count == 0 &&
                (command != 0x71 || DoomApp) && OutputSize-output.Count >= (command == 0x71 ? 270 : 10);
        }

        private bool ArmMedia(int length)
        {
            putArmed = putGood = writeComplete = false;
            mediaLength = 0;
            if (length < 3) return false;
            byte command = shared[Header];
            if (!CanCommitMedia(command)) return false;
            if (!(command == 0x31 && PlayerApp && length == 3) &&
                !(command == 0x6a && length == 7) &&
                !(command == 0x71 && length <= 3 + MediaPrefixMax)) return false;
            int bytes = shared[Header+1] | (shared[Header+2]<<8);
            if (bytes < 1 || bytes > MediaMax) return false;
            mediaLength = bytes;
            mediaCommand = command;
            if (command == 0x6a) mediaOffset = BitConverter.ToUInt32(shared,Header+3);
            // DOOM 1.4.5 registers link_media(0x71,0x71) in start(). Only
            // that active module may receive the ABI 1.13 command prefix.
            if (command == 0x71)
            {
                mediaPrefixLength = length-3;
                Buffer.BlockCopy(shared,Header+3,mediaPrefix,0,mediaPrefixLength);
            }
            putArmed = true;
            return true;
        }

        private void CommitMedia(byte command, int length, uint offset)
        {
            lastStep = command;
            if (command == 0x6a) ModulePut(incoming,0,length,offset);
            else if (command == 0x71)
            {
                if (!owner.LxCommand(command,incoming,0,length) && OutputSize-output.Count >= 6)
                    Ack(command,false);
            }
            else
            {
                response[0] = PlayerApp && direct == null ? owner.Player.Write(incoming,0,length) : (byte)2;
                Put32(response,1,(uint)owner.Player.Free);
                SendFrame(0xb1,5);
            }
        }

        private byte PrepareBlock()
        {
            if (remaining != 0) return 0;
            if (posted) return outstanding ? Send : (byte)(Send | Stale);
            if (outstanding && !echoGood)
            {
                writeComplete = false;
                badCopies++;
                if (++retries < 3)
                {
                    posted = true;
                    return Send | BadEcho;
                }
                gaveUp = true;
                remaining = Block;
                return BadEcho;
            }
            outstanding = echoGood = false;
            if (gaveUp || output.Count < Block) return 0;
            for (int i = 0; i < Block; i++) outbound[i] = output.Dequeue();
            sentBlocks++;
            posted = outstanding = true;
            retries = 0;
            return Send;
        }

        private static byte Checksum(byte[] data, int length)
        {
            int sum = 0;
            for (int i = 0; i < length; i++) sum += data[i];
            return unchecked((byte)~sum);
        }

        // A ZiFi frame can span many turns. Its XOR excludes the sync byte.
        // Never time out a complete response held back by a full output FIFO.
        private void Service(long clock)
        {
            if (size != 0 && size != expected && (clock < lastByte || clock - lastByte >= Timeout))
                size = 0;
            while (true)
            {
                if (sectorCount != 0 && !PumpSectors()) return;
                if (size != 0 && size == expected)
                {
                    if (!Reply(clock)) return;
                    size = 0;
                    // READN can start a stream even when the input ends here.
                    if (sectorCount != 0) continue;
                }
                if (input.Count == 0) return;
                byte value = input.Dequeue();
                if (size == 0 && value != Sync) continue;
                lastByte = clock;
                frame[size++] = value;
                if (size == 4)
                {
                    expected = 5 + frame[2] + (frame[3] << 8);
                    if (expected > frame.Length) size = 0;
                }
                if (size >= 5 && size == expected)
                {
                    int xor = 0;
                    for (int i = 1; i < size; i++) xor ^= frame[i];
                    if (xor != 0) size = 0;
                }
            }
        }

        private static void Put32(byte[] dest, int offset, uint value)
        {
            for (int i = 0; i < 4; i++) dest[offset + i] = (byte)(value >> (i * 8));
        }

        private uint Get32(int offset)
        {
            return (uint)(frame[offset] | (frame[offset+1] << 8) | (frame[offset+2] << 16) | (frame[offset+3] << 24));
        }

        private void SendFrame(byte command, int count)
        {
            byte xor = (byte)(command ^ count ^ (count >> 8));
            output.Enqueue(Sync);
            output.Enqueue(command);
            output.Enqueue((byte)count);
            output.Enqueue((byte)(count >> 8));
            for (int i = 0; i < count; i++)
            {
                output.Enqueue(response[i]);
                xor ^= response[i];
            }
            output.Enqueue(xor);
            if ((count & 1) == 0) output.Enqueue(0);
        }

        // Called on the emulation thread. The loader on the Z80 handles
        // the SD file requests. No path or file handle is passed to the host.
        internal bool QueueLxFrame(byte command, byte[] payload, int offset, int len)
        {
            if (!DoomApp || payload == null || offset < 0 || len < 0 || len > 255 ||
                offset > payload.Length-len || OutputSize-output.Count < ((len+6)&~1)) return false;
            if (!(command == 0xe4 && len == 8) && !(command == 0xe5 && len == 35) &&
                !(command >= 0xf0 && command <= 0xf7)) return false;
            Buffer.BlockCopy(payload,offset,response,0,len);
            SendFrame(command,len);
            shared[60] = 0xa5;
            return true;
        }

        private int Text(string value, int offset)
        {
            return System.Text.Encoding.ASCII.GetBytes(value, 0, value.Length, response, offset);
        }

        private void Link(bool write)
        {
            int addr = size >= 8 ? frame[4] | (frame[5] << 8) : 0;
            int words = size >= 8 ? frame[6] : 0;
            bool ok = words > 0 && words <= 16 && (addr & 3) == 0 && addr + words * 4 <= 256;
            if (write)
                ok = ok && words == 1 && size == 12 && owner.LinkWrite(addr, Get32(7));
            else
                for (int i = 0; ok && i < words; i++)
                {
                    uint word;
                    ok = owner.LinkRead(addr + i * 4, out word);
                    if (ok) Put32(response, 1 + i * 4, word);
                }
            response[0] = (byte)(ok ? 1 : 0);
            SendFrame((byte)(write ? 0xc6 : 0xc5), ok && !write ? 1 + 4 * words : 1);
        }

        private bool Reply(long clock)
        {
            byte command = frame[1];
            // Reserve enough space before consuming the frame or changing a
            // register. The echo and ping paths keep their exact FIFO limits.
            int need = command == 0 ? size + (size & 1) : command == 4 ? 6 : 270;
            if (command == 0x12) need = 1030;
            if (command == 0x2f && owner.Player.IsRadio) need = 480;
            if (command == 0x2c) need = 344; // 2 + 16 * 21, plus framing and padding
            bool lxCommand = command >= 0x70 && command <= 0x77 && DoomApp;
            // Command 76 may request up to eight 248-byte pieces in one
            // turn. Each carries seven header bytes and five framing bytes.
            if (lxCommand && command == 0x76) need = 8 * (248 + 7 + 5);
            if (OutputSize - output.Count < need) return false;
            if (command != 5) lastStep = command;
            if (lxCommand)
            {
                if (!owner.LxCommand(command,frame,4,size-5))
                {
                    error = "unsupported:" + command.ToString("X2");
                    if (OutputSize-output.Count >= 20) SendFrame(0xee,Text(error,0));
                }
                return true;
            }
            if (PlayerApp && command >= 0x2f && command <= 0x3f && command != 0x3e &&
                command != 0x34 && command != 0x35 && command != 0x37)
            {
                PlayerCommand(command,clock);
                return true;
            }
            switch (command)
            {
                case 0:
                    for (int i = 0; i < size; i++) output.Enqueue(frame[i]);
                    if ((size & 1) != 0) output.Enqueue(0);
                    error = "";
                    break;
                case 2:
                    SendFrame(0xfe, 0);
                    // Do not invent ESP heap, Wi-Fi, or a firmware revision.
                    string info = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "CTRL:SPI BOARD:VDAC4 LINK:{0}/{1}/{2}/{3}/{4}/{5}/{6} AUDIO:{8} TANG:{7:X8} PROXY:OFF FW:ZXMAK2-Redux",
                        turns, repeats, badRequests, sentBlocks, badCopies, receivedBlocks, rejectedBlocks, owner.LinkVersion, owner.AudioStatus);
                    SendFrame(0x82, Text(info, 0));
                    lastStep = 8;
                    error = "";
                    break;
                case 4: SendFrame(0xf0, 0); break;
                case 5:
                    response[0] = lastStep;
                    SendFrame(0x85, 1 + Text(error, 1));
                    break;
                case 0x0f:
                    SendFrame(0xfe, 0);
                    owner.ScheduleEspReset(clock);
                    break;
                case 1: case 3: case 0x10: case 0x11: case 0x12: case 0x13: case 0x14:
                case 0x20: case 0x21: case 0x22: case 0x23:
                    NetworkCommand(command);
                    break;
                case 0x15: case 0x16: case 0x17: case 0x18: case 0x19: case 0x1e:
                    DiskCommand(command);
                    break;
                case 0x2a: case 0x2b: PathCommand(command); break;
                case 0x2c: case 0x2d: CoreCommand(command); break;
                case 0x3e: LinkProbe(); break;
                case 0x32: // AUDIO_CLOSE for the standalone test generator
                    if (videoApp) goto default;
                    owner.StopTone();
                    Ack(command,true);
                    break;
                case 0x33:
                    // The resident service has a shorter record than PLAYER.
                    // WC uses the length to decide whether to restart the app.
                    Array.Clear(response,0,32);
                    if (owner.ToneActive) response[0] = 3;
                    response[23] = (byte)owner.DacVolume;
                    SendFrame(0xb3,32);
                    break;
                case 0x34: // AUDIO_TONE, six payload bytes
                    Ack(command,size >= 11 && owner.StartTone(frame[4],frame[5] | (frame[6]<<8),
                        frame[7] | (frame[8]<<8),frame[9]));
                    break;
                case 0x35: // AUDIO_VOLUME for the shared ESP DAC
                    if (size >= 6) owner.SetVolume(frame[4]);
                    Ack(command,size >= 6);
                    break;
                case 0x69: case 0x6a: case 0x6b: case 0x6c: case 0x6d:
                    ModuleCommand(command,clock);
                    break;
                case 0x70: case 0x71: case 0x72: case 0x73:
                    if (coreApp) { CoreControl(command); break; }
                    if (command == 0x71) goto default;
                    goto case 0x76;
                case 0x76: case 0x77:
                case 0x78: case 0x79: case 0x7a: case 0x7b:
                    if (videoApp) { VideoCommand(command,clock); break; }
                    goto default;
                case 0xe0:
                    if (active == null || active.Name != "ROOMTEST.ELF") goto default;
                    response[0] = size == 8 ? owner.LxInput(frame) : (byte)0;
                    SendFrame(0xf1,1);
                    break;
                case 0x45: case 0x46: Link(command == 0x46); break;
                default:
                    error = "unsupported:" + command.ToString("X2");
                    SendFrame(0xee, Text(error, 0));
                    break;
            }
            return true;
        }
    }
}
