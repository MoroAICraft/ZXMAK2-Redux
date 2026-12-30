using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ZXMAK2.Hardware.Circuits.Ata
{
    // One monitor per connection. Never issue guest-supplied IOCTLs or move a
    // host tray. Slow queries run off the Z80, UI and mixer threads.
    internal sealed class CdMonitor
    {
        private readonly DriveInfo drive;
        private readonly object gate = new object();
        private int lastPoll;
        private bool pending;
        private uint? counter;
        private volatile CdLayout current;
        private volatile bool loading = true;
        private volatile bool denied;

        internal CdMonitor(DriveInfo drive, bool waitAtConnect)
        {
            this.drive = drive;
            Poll(true);
            // Keep the synchronous fast path for existing ATAPI callers, with
            // a bounded wait at device connect only (not per command).
            if (waitAtConnect) lock (gate) if (loading) Monitor.Wait(gate, 200);
        }

        internal CdLayout Current { get { Poll(false); return current; } }
        internal bool Loading { get { return loading; } }
        internal bool Denied { get { return denied; } }

        internal void Poll(bool force)
        {
            int now = Environment.TickCount;
            lock (gate)
            {
                if (pending || (!force && unchecked((uint)(now - lastPoll)) < 500)) return;
                pending = true;
                ThreadPool.QueueUserWorkItem(Refresh);
            }
        }

        private void Refresh(object state)
        {
            CdLayout next = null;
            uint? change = null;
            bool blocked = false;
            try
            {
                if (drive.DriveType == DriveType.CDRom)
                {
                    uint volume = 0;
                    try
                    {
                        if (drive.IsReady)
                            volume = (uint)Math.Min(uint.MaxValue, drive.TotalSize / AtapiPasser.BlockSize);
                    }
                    catch (IOException) { } // An audio CD need not have a filesystem.
                    catch (UnauthorizedAccessException) { blocked = true; }
                    using (var handle = AtapiPasser.OpenRead(drive.Name))
                    {
                        if (!handle.IsInvalid)
                        {
                            var verify = Query(handle, 0x2D4800, null, 4); // STORAGE_CHECK_VERIFY
                            if (verify != null && verify.Length == 4) change = BitConverter.ToUInt32(verify, 0);
                            byte[] session = Query(handle, 0x24054, new byte[] { 1, 0, 0, 0 }, 12);
                            next = CdLayout.Parse(Query(handle, 0x24054, new byte[4], 804), false, session, volume);
                            if (next == null)
                                next = CdLayout.Parse(Query(handle, 0x24054, new byte[] { 128, 0, 0, 0 }, 804), true, session, volume);
                            if (next == null)
                                next = CdLayout.Parse(Query(handle, 0x24000, null, 804), true, session, volume);
                        }
                        else blocked = Marshal.GetLastWin32Error() == 5;
                    }
                    // Older logical DATA drives and DVDs need not implement CD TOC.
                    if (next == null) next = CdLayout.Data(volume);
                }
            }
            catch (Exception ex) { blocked = ex is UnauthorizedAccessException; }
            finally
            {
                lock (gate)
                {
                    if (next == null || !next.SameAs(current) ||
                        (counter.HasValue && change.HasValue && counter != change))
                        current = next;
                    counter = change;
                    denied = blocked && next == null;
                    lastPoll = Environment.TickCount;
                    pending = false;
                    loading = false;
                    Monitor.PulseAll(gate);
                }
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inputLength,
            [Out] byte[] output, int outputLength, out int returned, IntPtr overlapped);

        private static byte[] Query(SafeFileHandle h, uint code, byte[] input, int length)
        {
            var bytes = new byte[length];
            int n;
            if (!DeviceIoControl(h, code, input, input == null ? 0 : input.Length,
                bytes, length, out n, IntPtr.Zero) || n <= 0 || n > length) return null;
            if (n != length) Array.Resize(ref bytes, n);
            return bytes;
        }
    }
}
