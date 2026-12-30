using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace ZXMAK2.Hardware.TsConf
{
    // One session per APP_START. Only the installed worker path is executable.
    // The guest supplies bytes to an interpreter, never a Windows program or path.
    internal sealed class Vdac4LxWorker : IDisposable
    {
        private readonly Process process = new Process();
        private readonly AutoResetEvent ready = new AutoResetEvent(false);
        private readonly AutoResetEvent request = new AutoResetEvent(false);
        private Thread thread;
        private volatile bool stopping;
        private volatile string error;
        private byte[] image;
        private string fileName;
        internal string Identity { get; private set; }
        internal byte[] Video { get; private set; }
        internal readonly byte[] Audio = new byte[147456];
        internal int VideoBytes, AudioBytes;
        internal bool Stopped { get; private set; }
        // Only the emulation thread owns Ft812. The pipe thread exchanges
        // buffers at the request/ready barriers and never touches the device.
        private readonly byte[] packet = new byte[4];
        private bool inputPending;
        private byte[] command;
        private int commandBytes;
        internal byte[] Frames { get; private set; }
        internal int FrameBytes;
        internal uint ReadTime, ReadValue;
        internal int ReadAddress;

        internal void Start(Vdac4Modules.Entry entry)
        {
            if (!Environment.Is64BitOperatingSystem || entry.Image == null)
                throw new NotSupportedException("VDAC4 LX7 requires Windows x64");
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"Lib\Native");
            image = entry.Image;
            fileName = entry.Name;
            // The producer checks 512 KiB before appending its last record,
            // which can contain 64,000 bytes plus a 12-byte header.
            Video = new byte[fileName == "DOOM.ELF" ? 576 * 1024 : 528384];
            if (fileName == "DOOM.ELF")
            {
                command = new byte[4 + 8 + 8192]; // header, ABI prefix and one DMA payload
                Frames = new byte[4096];
            }
            process.StartInfo = new ProcessStartInfo {
                FileName = Path.Combine(dir, "Vdac4LX7.exe"), WorkingDirectory = dir,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = false
            };
            if (!process.Start()) throw new IOException("LX7 worker did not start");
            thread = new Thread(Pump) { IsBackground = true, Name = "VDAC4 LX7" };
            thread.Start();
            Wait(5000);
        }

        private static void Read(Stream stream, byte[] buffer, int length)
        {
            if (length < 0 || length > buffer.Length) throw new InvalidDataException("LX7 packet length");
            int offset = 0;
            while (offset < length)
            {
                int n = stream.Read(buffer, offset, length - offset);
                if (n == 0) throw new EndOfStreamException("LX7 closed");
                offset += n;
            }
        }

        private void Pump()
        {
            try
            {
                using (var tx = process.StandardInput.BaseStream)
                using (var rx = process.StandardOutput.BaseStream)
                    Exchange(tx, rx);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                ready.Set();
            }
        }

        private void ReadFrames(Stream rx, byte[] header)
        {
            Read(rx, header, 4);
            FrameBytes = BitConverter.ToInt32(header, 0);
            Read(rx, Frames, FrameBytes);
        }

        private void Exchange(Stream tx, Stream rx)
        {
            var header = new byte[16];
            Buffer.BlockCopy(BitConverter.GetBytes(image.Length), 0, header, 0, 4);
            Encoding.ASCII.GetBytes(fileName, 0, fileName.Length, header, 4);
            tx.Write(header, 0, 16);
            tx.Write(image, 0, image.Length);
            tx.Flush();
            image = null;
            Read(rx, header, 4);
            int n = BitConverter.ToInt32(header, 0);
            if (n < 4 || n > 80) throw new InvalidDataException("LX7 app descriptor");
            byte[] id = new byte[n];
            Read(rx, id, n);
            Identity = Encoding.ASCII.GetString(id);
            while (true)
            {
                Read(rx, header, 8);
                VideoBytes = BitConverter.ToInt32(header, 0);
                AudioBytes = BitConverter.ToInt32(header, 4);
                if (AudioBytes == -1)
                {
                    if (fileName != "ROOMTEST.ELF" && Frames == null) throw new InvalidDataException("Unexpected LX7 FT request");
                    Read(rx, header, 8);
                    ReadTime = BitConverter.ToUInt32(header, 0);
                    ReadAddress = BitConverter.ToInt32(header, 4);
                    Read(rx, Video, VideoBytes);
                    ready.Set();
                    request.WaitOne();
                    if (stopping) return; // discard an incomplete transaction
                    uint word = ReadValue;
                    for (int i=0; i<4; i++) header[i] = unchecked((byte)(word >> (8*i)));
                    tx.Write(header,0,4);
                    tx.Flush();
                    continue;
                }
                Read(rx, Video, VideoBytes);
                Read(rx, Audio, AudioBytes);
                // Only complete batches contain events. A synchronous FT
                // read above must receive its word before execution resumes.
                if (Frames != null) ReadFrames(rx, header);
                for (;;)
                {
                    ready.Set();
                    request.WaitOne();
                    if (stopping) break;
                    if (commandBytes != 0)
                    {
                        tx.Write(command, 0, commandBytes);
                        tx.Flush();
                        ReadFrames(rx, header);
                        commandBytes = 0;
                        continue;
                    }
                    if (!inputPending) break;
                    tx.Write(packet, 0, 4);
                    tx.Flush();
                    Read(rx, packet, 2);
                    inputPending = false;
                }
                bool end = stopping;
                tx.WriteByte(end ? (byte)0 : (byte)1);
                tx.Flush();
                if (end)
                {
                    Read(rx, header, 4);
                    Stopped = Encoding.ASCII.GetString(header, 0, 4) == "STOP";
                    break;
                }
            }
        }

        // Interactive guests do not prefetch. Their Z80 callback can run
        // between completed batches, including during Tang configuration.
        internal byte Input(byte[] frame)
        {
            packet[0] = 2;
            Buffer.BlockCopy(frame,4,packet,1,3);
            inputPending = true;
            request.Set();
            Wait(500);
            if (inputPending || packet[0] != 0xf1 || packet[1] > 1)
                throw new InvalidDataException("Invalid LX7 input reply");
            return packet[1];
        }

        internal void Command(byte op, byte[] data, int offset, int len)
        {
            if (command == null || data == null || op < 0x70 || op > 0x77 || offset < 0 ||
                len < 0 || len > command.Length - 4 || offset > data.Length - len)
                throw new InvalidDataException("Invalid LX7 command");
            command[0] = 3;
            command[1] = op;
            command[2] = unchecked((byte)len);
            command[3] = (byte)(len >> 8);
            Buffer.BlockCopy(data, offset, command, 4, len);
            commandBytes = len + 4;
            request.Set();
            Wait(1000);
            if (commandBytes != 0) throw new InvalidDataException("LX7 command incomplete");
        }

        internal void Next() { request.Set(); }
        internal void Wait(int timeout)
        {
            if (!ready.WaitOne(timeout)) throw new TimeoutException("ESP32-S3 timeout");
            if (error != null) throw new IOException(error);
        }

        public void Dispose()
        {
            stopping = true;
            request.Set();
            try
            {
                if (thread != null && thread.IsAlive) thread.Join(250);
                if (!process.WaitForExit(100))
                {
                    process.Kill();
                    process.WaitForExit(500);
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally
            {
                process.Dispose();
                if (thread == null || !thread.IsAlive || thread.Join(250))
                {
                    ready.Close();
                    request.Close();
                }
            }
        }
    }

    internal sealed partial class Vdac4
    {
        private Vdac4LxWorker lx;
        private Vdac4LxAudio lxAudio;
        private uint lxTime;
        private bool lxFirst, lxRoom, lxDoom;
        private uint lxFtEpoch;

        internal bool LxCommand(byte command, byte[] data, int offset, int len)
        {
            if (!lxDoom || lx == null) return false;
            try
            {
                lx.Command(command, data, offset, len);
                return lx.FrameBytes != 0 && FlushLxFrames();
            }
            catch (Exception ex) { FailLx(ex); return false; }
        }

        // Dispatch in wire order, on the emulation thread. The Z80 loader
        // services the file requests through its own virtual disk interface.
        internal bool FlushLxFrames()
        {
            if (!lxDoom || lx == null) return false;
            for (int i = 0; i < lx.FrameBytes; )
            {
                if (lx.FrameBytes - i < 3)
                {
                    FailLx(new InvalidDataException("Short LX7 event"));
                    return false;
                }
                byte op = lx.Frames[i];
                int n = BitConverter.ToUInt16(lx.Frames, i + 1);
                i += 3;
                if (n > lx.FrameBytes - i || esp == null || !esp.QueueLxFrame(op, lx.Frames, i, n))
                {
                    FailLx(new InvalidDataException("Rejected LX7 event " + op.ToString("X2")));
                    return false;
                }
                i += n;
            }
            lx.FrameBytes = 0;
            return true;
        }

        internal byte LxInput(byte[] frame)
        {
            if (lx == null || !lxRoom) return 0;
            try { return lx.Input(frame); }
            catch (Exception ex) { FailLx(ex); return 0; }
        }

        internal string LxError { get; private set; }
        internal string LxIdentity { get { return lx == null ? null : lx.Identity; } }
        internal bool LxActive { get { return lx != null; } }
        internal bool LxStopped { get; private set; }

        internal string StartLx(Vdac4Modules.Entry entry, long time)
        {
            if (!monitor || !Armed || demoRequested || LxActive || (esp != null && esp.CardHeld) ||
                (slot != Slot.Evo && slot != Slot.Ft)) return null;
            LxError = null;
            LxStopped = false;
            lx = new Vdac4LxWorker();
            try
            {
                lx.Start(entry);
                lxRoom = entry.Name == "ROOMTEST.ELF";
                lxDoom = entry.Name == "DOOM.ELF";
                if (lxDoom ? (lx.Identity != "doom\0" + "1.4.5\0" || lx.AudioBytes == -1)
                           : lxRoom ? (lx.Identity != "roomtest\0" + "0.4\0" || lx.VideoBytes != 0 || lx.AudioBytes != 0)
                           : (lx.Identity != "boing\0" + "1.1\0" || lx.VideoBytes <= 0 || lx.AudioBytes <= 0))
                    throw new InvalidDataException("Unexpected LX7 application");
                StopTone();
                Player.Stop();
                lxTime = lxFtEpoch = 0;
                lxFirst = !lxRoom && !lxDoom;
                if (lxDoom)
                {
                    // The launcher still owns FT during WAD selection. The
                    // worker can already handle cache commands on the ESP.
                    ApplyLx();
                    return lx.Identity;
                }
                accepted = false;
                if (slot == Slot.Evo)
                {
                    slot = Slot.LoadingFt;
                    next = After(time, Load);
                }
                else OpenLx(time);
                return lx.Identity;
            }
            catch (Exception ex) { FailLx(ex); return null; }
        }

        private void OpenLx(long clock)
        {
            if (!LxOpenFt(clock)) throw new InvalidDataException("ESP FT812 host not available");
            if (lxRoom || lxDoom) return;
            if (lxAudio == null) lxAudio = new Vdac4LxAudio();
            if (!lxAudio.Open(22050, 2)) throw new InvalidDataException("ESP PCM format");
        }

        private void FailLx(Exception ex)
        {
            LxError = ex.Message;
            Trace.TraceError("VDAC4 LX7: {0}", LxError);
            StopLx();
        }

        internal void StopLx()
        {
            if (lx == null) return;
            LxFtClose();
            if (lxAudio != null) lxAudio.Close();
            var session = lx;
            lx = null;
            lxRoom = lxDoom = false;
            if (esp != null) esp.ForgetLx();
            session.Dispose();
            LxStopped = session.Stopped;
        }

        // The first ELF transfer can follow several seconds of Z80 activity.
        // Rebase guest timestamps at takeover, without reloading RAM_G.
        private long LxBusClock(uint ms)
        {
            if (lxDoom && !lxFtLive)
            {
                OpenLx(last);
                lxFtEpoch = ms;
            }
            if (ms < lxFtEpoch) throw new InvalidDataException("LX7 FT clock before handover");
            return LxFtClock(ms - lxFtEpoch);
        }

        private void ApplyWrites(uint through)
        {
            for (int i = 0; i < lx.VideoBytes; )
            {
                if (lx.VideoBytes - i < 12) throw new InvalidDataException("Short FT packet");
                uint ms = BitConverter.ToUInt32(lx.Video, i);
                int addr = BitConverter.ToInt32(lx.Video, i + 4);
                int len = BitConverter.ToInt32(lx.Video, i + 8);
                i += 12;
                if (ms > through || len > lx.VideoBytes - i ||
                    !LxFtWrite(addr, lx.Video, i, len, LxBusClock(ms)))
                    throw new InvalidDataException("Invalid FT transaction");
                i += len;
            }
        }

        private void ApplyLx()
        {
            ApplyWrites(lxTime);
            for (int i = 0; i < lx.AudioBytes; )
            {
                if (lx.AudioBytes - i < 8) throw new InvalidDataException("Short PCM packet");
                int frames = BitConverter.ToInt32(lx.Audio, i + 4);
                i += 8;
                if (lxDoom && frames == 0)
                {
                    int rate = BitConverter.ToInt32(lx.Audio, i - 8);
                    if (lxAudio == null) lxAudio = new Vdac4LxAudio();
                    if (!lxAudio.Open(rate, 2)) throw new InvalidDataException("ESP PCM format");
                    continue;
                }
                if (frames <= 0 || frames > (lx.AudioBytes - i) / 8 || lxAudio == null || !lxAudio.Write(lx.Audio, i, frames))
                    throw new InvalidDataException("Invalid PCM block");
                i += frames * 8;
            }
            if (lxFtLive && !LxFtAdvance(LxBusClock(lxTime))) throw new InvalidDataException("Invalid FT clock");
        }

        private void PresentInteractive()
        {
            lxTime = checked(lxTime + 20);
            lx.Next();
            for (int reads=0; ; ++reads)
            {
                lx.Wait(lxDoom ? 1000 : 500);
                if (lx.AudioBytes != -1) break;
                if (reads >= 256 || lx.ReadTime > lxTime)
                    throw new InvalidDataException("Unexpected LX7 FT read");
                ApplyWrites(lx.ReadTime);
                lx.ReadValue = LxFtRead(lx.ReadAddress, LxBusClock(lx.ReadTime));
                lx.Next();
            }
            if (!lxDoom && lx.AudioBytes != 0) throw new InvalidDataException("Unexpected LX7 audio");
            ApplyLx();
            if (lxDoom && FlushLxFrames() && lxAudio != null && lxAudio.Active)
                lxAudio.Render(sampleRate, volume);
        }

        // The TS-Conf mixer consumes one 20 ms packet per Present. Do not
        // charge emulated milliseconds again in the CPU or SPI callbacks.
        private void PresentLx()
        {
            try
            {
                if (lxRoom || lxDoom) { PresentInteractive(); return; }
                if (lxFirst)
                {
                    ApplyLx();
                    lxFirst = false;
                    lx.Next();
                }
                lx.Wait(500);
                lxTime = checked(lxTime + 20);
                ApplyLx();
                lx.Next();
                lxAudio.Render(sampleRate, volume);
            }
            catch (Exception ex) { FailLx(ex); }
        }
    }
}
