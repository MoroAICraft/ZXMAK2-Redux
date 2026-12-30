using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ZXMAK2.Hardware.TsConf
{
    // One new mailbox per connection. Only the worker touches DNS and sockets.
    // The VM thread only moves bounded byte arrays, including on F12/disconnect.
    internal sealed partial class ZiFiConnection
    {
        private readonly int Capacity;
        // UART and SPI may both be busy. A client can reconnect while its
        // previous worker is unwinding. Allow one successor per cancelled
        // slot, never more than two workers or an unbounded connect queue.
        private static readonly ZiFiConnection[] Slots = new ZiFiConnection[2];
        private ZiFiConnection next;
        private readonly ZiFiMode mode;
        private readonly string host, path;
        private readonly int port;
        private readonly object sync = new object();
        private readonly byte[] received;
        private int offset, used;
        private byte[] request;
        private volatile bool cancelled, opened, finished, sent;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private readonly int deadline;
        private volatile Socket activeSocket;
        private ZiFiConnection(ZiFiMode mode, string host, int port, string path, int timeout, bool radio, bool secure)
        {
            this.radio = radio;
            this.secureRadio = secure;
            Capacity = radio ? 512*1024 : 5760;
            received = new byte[Capacity];
            this.mode = mode;
            this.host = host;
            this.port = port;
            this.path = path;
            deadline = path == null || radio ? timeout : 30000;
        }

        internal bool Opened { get { return opened; } }
        internal int ConnectMs { get; private set; }
        internal bool Finished { get { return finished || (!opened && timer.ElapsedMilliseconds >= deadline); } }
        internal bool Sent { get { return sent; } }
        internal int Available { get { lock (sync) return used; } }

        // Test mode is limited to the bundled loopback test. In Internet mode
        // use the numeric result of the same lookup that passed the range check.
        private static bool Public(IPAddress address)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = address.GetAddressBytes();
            int a = b[0], n = b[1];
            if (a == 0 || a == 10 || a == 127 || a >= 224) return false;
            if (a == 100 && n >= 64 && n <= 127) return false;
            if (a == 169 && n == 254 || a == 172 && n >= 16 && n <= 31) return false;
            if (a == 192 && (n == 168 || n == 0 && (b[2] == 0 || b[2] == 2) ||
                n == 88 && b[2] == 99)) return false;
            if (a == 198 && (n == 18 || n == 19 || n == 51 && b[2] == 100)) return false;
            return !(a == 203 && n == 0 && b[2] == 113);
        }

        private static bool Allowed(ZiFiMode mode, string host, int port)
        {
            if (mode == ZiFiMode.LocalTest)
                return host == "127.0.0.1" && port == 18146;
            if (mode == ZiFiMode.Internet)
            {
                if (port <= 0 || port > 65535 || host.Length < 3 || host.Length > 253 ||
                    !host.Contains(".") || host.EndsWith(".",StringComparison.Ordinal) ||
                    host.EndsWith(".local",StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase)) return false;
                IPAddress address;
                if (IPAddress.TryParse(host,out address)) return Public(address);
                return Uri.CheckHostName(host) == UriHostNameType.Dns;
            }
            return false;
        }

        internal static ZiFiConnection Start(ZiFiMode mode, string host, int port, string path = null, int timeout = 10000)
        {
            return StartCore(mode,host,port,path,timeout,false,false);
        }

        private static ZiFiConnection StartCore(ZiFiMode mode,string host,int port,string path,
            int timeout,bool radio,bool secure)
        {
            if (!Allowed(mode,host,port)) return null;
            lock (Slots)
            {
                int slot = Array.IndexOf(Slots,null);
                if (slot < 0)
                {
                    foreach (var active in Slots)
                    {
                        if (!active.cancelled || (active.next != null && !active.next.cancelled)) continue;
                        active.next = new ZiFiConnection(mode,host,port,path,timeout,radio,secure);
                        return active.next;
                    }
                    return null;
                }
                var connection = new ZiFiConnection(mode,host,port,path,timeout,radio,secure);
                Slots[slot] = connection;
                if (ThreadPool.QueueUserWorkItem(delegate { RunSlot(slot,connection); })) return connection;
                Slots[slot] = null;
                return null;
            }
        }

        private static void RunSlot(int slot, ZiFiConnection current)
        {
            while (current != null)
            {
                try { current.Run(current.mode,current.host,current.port,current.path); }
                finally
                {
                    lock (Slots)
                    {
                        current.finished = true;
                        Slots[slot] = current.next;
                        current.next = null;
                        current = Slots[slot];
                    }
                }
            }
        }

        internal void Cancel()
        {
            if (cancelled) return;
            cancelled = true;
            var current = activeSocket;
            if (current != null) ThreadPool.QueueUserWorkItem(delegate {
                try { current.Close(0); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            });
        }

        internal bool Send(byte[] data)
        {
            lock (sync)
            {
                if (!opened || finished || cancelled || request != null) return false;
                sent = false;
                request = data;
                return true;
            }
        }

        internal int Take(byte[] data, int length, int start = 0)
        {
            lock (sync)
            {
                int n = Math.Min(used,length);
                int first = Math.Min(n,Capacity-offset);
                Buffer.BlockCopy(received,offset,data,start,first);
                if (n > first) Buffer.BlockCopy(received,0,data,start+first,n-first);
                offset = (offset+n) % Capacity;
                used -= n;
                return n;
            }
        }

        private bool Connect(Socket socket, ZiFiMode mode, string host, int port)
        {
            if (cancelled || Finished || !Allowed(mode,host,port)) return false;
            IPAddress address;
            if (!IPAddress.TryParse(host,out address))
            {
                foreach (var ip in Dns.GetHostAddresses(host))
                    if (Public(ip)) { address = ip; break; }
            }
            if (address == null || cancelled || Finished ||
                (mode == ZiFiMode.Internet && !Public(address))) return false;
            var ar = socket.BeginConnect(address,port,null,null);
            // Do not dispose an event while the runtime may still signal it.
            while (!ar.IsCompleted)
            {
                if (cancelled || Finished) return false;
                Thread.Sleep(10);
            }
            socket.EndConnect(ar);
            return !cancelled && !Finished;
        }

        private void Append(byte[] buffer, int start, int count)
        {
            lock (sync)
            {
                int end = (offset+used)%Capacity;
                int first = Math.Min(count,Capacity-end);
                Buffer.BlockCopy(buffer,start,received,end,first);
                if (count > first) Buffer.BlockCopy(buffer,start+first,received,0,count-first);
                used += count;
            }
        }

        private void Run(ZiFiMode mode, string host, int port, string path)
        {
            try
            {
                if (cancelled) return;
                if (path != null) { Fetch(mode,host,port,path); return; }
                using (var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                {
                    activeSocket = socket;
                    socket.SendTimeout = 3000;
                    socket.ReceiveTimeout = 3000;
                    socket.NoDelay = true;
                    if (!Connect(socket,mode,host,port)) return;
                    ConnectMs = (int)Math.Min(65535,timer.ElapsedMilliseconds);
                    opened = true;
                    var buffer = new byte[1460];
                    while (!cancelled)
                    {
                        byte[] packet;
                        int space;
                        lock (sync) { packet = request; space = Capacity-used; }
                        if (packet != null)
                        {
                            for (int pos=0; pos<packet.Length; )
                            {
                                if (cancelled) return;
                                int n = socket.Send(packet,pos,packet.Length-pos,SocketFlags.None);
                                if (n == 0) return;
                                pos += n;
                            }
                            lock (sync) { request = null; sent = true; }
                        }
                        if (space == 0) { Thread.Sleep(10); continue; }
                        if (!socket.Poll(10000,SelectMode.SelectRead)) continue;
                        int count = socket.Receive(buffer,0,Math.Min(space,buffer.Length),SocketFlags.None);
                        if (count == 0) break;
                        Append(buffer,0,count);
                    }
                }
            }
            catch (SocketException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.Security.SecurityException) { }
            catch (System.IO.IOException) { }
            catch (System.Security.Authentication.AuthenticationException) { }
            catch (System.Security.Cryptography.CryptographicException) { }
            catch (NotSupportedException) { }
            catch (FormatException) { }
            finally
            {
                activeSocket = null;
            }
        }
    }
}
