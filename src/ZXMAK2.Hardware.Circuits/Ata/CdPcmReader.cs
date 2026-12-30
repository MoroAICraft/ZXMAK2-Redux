using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ZXMAK2.Hardware.Circuits.Ata
{
    // One bounded queue per playing drive. Only the producer calls Windows.
    // The consumer never waits for I/O and never advances on an underrun.
    internal sealed class CdPcmReader
    {
        internal const int Samples = 588;
        private const int Bytes = Samples * 4;
        private const int Batch = 16;
        private const int Capacity = 64 * Samples;
        private readonly object gate = new object();
        private readonly uint[] ring = new uint[Capacity];
        private readonly byte[] scratch = new byte[Batch * Bytes + 4095];
        private readonly WaitCallback fill;
        private int head, count, generation;
        private uint next, end;
        private string drive;
        private bool scheduled, failed;

        internal CdPcmReader() { fill = Fill; }

        internal void Start(string name, uint from, uint until)
        {
            lock (gate)
            {
                generation++;
                drive = name;
                next = from;
                end = until;
                head = count = 0;
                failed = false;
                Schedule();
            }
        }

        internal void Stop()
        {
            lock (gate)
            {
                generation++;
                head = count = 0;
                next = end = 0;
                failed = false;
            }
        }

        private void Schedule()
        {
            if (scheduled || failed || next >= end || count > Capacity - Batch * Samples) return;
            scheduled = true;
            ThreadPool.QueueUserWorkItem(fill);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawRead
        {
            internal long DiskOffset;
            internal int SectorCount;
            internal int TrackMode;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref RawRead request,
            int inputLength, IntPtr output, int outputLength, out int returned, IntPtr overlapped);

        private static bool Read(SafeFileHandle h, uint lba, int sectors, IntPtr dest)
        {
            // RAW_READ_INFO counts the input offset in 2048-byte units, even
            // for CDDA (track mode 2) with 2352-byte output sectors.
            var request = new RawRead { DiskOffset = (long)lba * 2048, SectorCount = sectors, TrackMode = 2 };
            int got;
            return DeviceIoControl(h, 0x2403E, ref request, 16, dest, sectors * Bytes, out got, IntPtr.Zero)
                && got == sectors * Bytes;
        }

        private void Fill(object unused)
        {
            int epoch;
            string name;
            lock (gate) { epoch = generation; name = drive; }
            var pin = default(GCHandle);
            try
            {
                pin = GCHandle.Alloc(scratch, GCHandleType.Pinned);
                var ptr = pin.AddrOfPinnedObject();
                int offset = (int)((-ptr.ToInt64()) & 4095);
                using (var handle = AtapiPasser.OpenRead(name))
                {
                    if (handle.IsInvalid) throw new IOException("Cannot open CDDA drive, Win32 " + Marshal.GetLastWin32Error());
                    int chunk = Batch;
                    while (true)
                    {
                        uint lba;
                        int n;
                        lock (gate)
                        {
                            if (generation != epoch || next >= end || count > Capacity - Batch * Samples) return;
                            lba = next;
                            n = (int)Math.Min(end - next, (uint)chunk);
                        }
                        if (!Read(handle, lba, n, IntPtr.Add(ptr, offset)))
                        {
                            // Some drivers limit the number of sectors per transfer.
                            if (n > 1) { chunk = 1; continue; }
                            throw new IOException("CDDA read failed at LBA " + lba + ", Win32 " + Marshal.GetLastWin32Error());
                        }
                        lock (gate)
                        {
                            if (generation != epoch) return;
                            int tail = (head + count) % Capacity;
                            int first = Math.Min(Capacity - tail, n * Samples);
                            Buffer.BlockCopy(scratch, offset, ring, tail * 4, first * 4);
                            if (first < n * Samples)
                                Buffer.BlockCopy(scratch, offset + first * 4, ring, 0, (n * Samples - first) * 4);
                            count += n * Samples;
                            next += (uint)n;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    if (generation != epoch) return;
                    failed = true;
                }
                Logger.Warn("CD audio: {0}", ex.Message);
            }
            finally
            {
                if (pin.IsAllocated) pin.Free();
                lock (gate)
                {
                    scheduled = false;
                    Schedule(); // a new seek may have superseded a pending read
                }
            }
        }

        // At 44100 Hz the consumer simply copies the original stereo frames.
        // At other mixer rates phase is carried across frames and sector boundaries.
        internal int Pull(uint[] output, int index, int length, int rate, ref int phase,
            out int consumed, out bool error)
        {
            lock (gate)
            {
                int before = count;
                int produced = 0;
                if (rate == 44100)
                {
                    produced = Math.Min(length, count);
                    int first = Math.Min(Capacity - head, produced);
                    Array.Copy(ring, head, output, index, first);
                    if (first < produced) Array.Copy(ring, 0, output, index + first, produced - first);
                    head = (head + produced) % Capacity;
                    count -= produced;
                }
                else
                {
                    while (produced < length && count != 0)
                    {
                        int advance = (phase + 44100) / rate;
                        if ((advance > count || (phase != 0 && count < 2)) && next < end && !failed) break;
                        uint a = ring[head], b = count > 1 ? ring[(head + 1) % Capacity] : a;
                        int l = (short)a, r = (short)(a >> 16);
                        l += (int)((long)((short)b - l) * phase / rate);
                        r += (int)((long)((short)(b >> 16) - r) * phase / rate);
                        output[index + produced++] = (uint)(ushort)l | ((uint)(ushort)r << 16);
                        phase = (phase + 44100) % rate;
                        advance = Math.Min(count, advance);
                        head = (head + advance) % Capacity;
                        count -= advance;
                    }
                }
                consumed = before - count;
                error = failed && count == 0;
                Schedule();
                return produced;
            }
        }
    }
}
