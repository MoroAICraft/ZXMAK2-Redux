using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Globalization;

namespace ZXMAK2.Hardware.TsConf
{
    // VDAC4 NET_HTTP_GET. Never buffer a complete download, and never let
    // the host HTTP stack resolve a name a second time or follow redirects.
    internal sealed partial class ZiFiConnection
    {
        internal int HttpStatus { get; private set; }
        internal uint HttpLength { get; private set; }
        internal bool ShortBody { get; private set; }

        private static bool SafePath(string path)
        {
            if (path.Length == 0 || path.Length >= 384 || path[0] != '/') return false;
            foreach (char c in path)
                if (c <= 32 || c >= 127 || c == '\\') return false;
            return true;
        }

        private bool Header(Stream stream, byte[] bytes, out int end, out int buffered)
        {
            end = buffered = 0;
            while (!cancelled && !Finished && buffered < bytes.Length)
            {
                int n = stream.Read(bytes,buffered,Math.Min(1460,bytes.Length-buffered));
                if (n == 0) break;
                int start = Math.Max(3,buffered);
                buffered += n;
                for (int i=start; i<buffered; ++i)
                    if (bytes[i-3] == 13 && bytes[i-2] == 10 && bytes[i-1] == 13 && bytes[i] == 10)
                    {
                        end = i+1;
                        return true;
                    }
            }
            return false;
        }

        private static string[] ResponseLines(byte[] bytes,int length,bool radio)
        {
            string[] lines = Encoding.ASCII.GetString(bytes,0,length).Split(new[]{"\r\n"},StringSplitOptions.None);
            if (radio && lines[0].StartsWith("ICY ",StringComparison.Ordinal))
                lines[0] = "HTTP/1.0 "+lines[0].Substring(4);
            return lines;
        }

        private void Fetch(ZiFiMode mode, string host, int port, string path)
        {
            var bytes = new byte[8192];
            bool tls = radio ? secureRadio : port == 443;
            for (int hop=0; hop<5; hop++)
            {
                if (!SafePath(path) || cancelled || Finished) return;
                using (var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                {
                    activeSocket = socket;
                    socket.SendTimeout = socket.ReceiveTimeout = radio ? 8000 : 10000;
                    if (!Connect(socket,mode,host,port)) return;
                    using (var wire = new NetworkStream(socket,false))
                    using (var secure = tls ? new SslStream(wire,true) : null)
                    {
                        Stream stream = wire;
                        if (secure != null)
                        {
                            // The older Hardware reference assembly has no name for TLS 1.2.
                            const SslProtocols tls12 = (SslProtocols)3072;
                            secure.AuthenticateAsClient(host,null,tls12,true);
                            stream = secure;
                        }
                        if (cancelled || Finished) return;
                        string authority = host + ((tls && port==443) || (!tls && port==80) ?
                            "" : ":"+port.ToString(CultureInfo.InvariantCulture));
                        byte[] request = Encoding.ASCII.GetBytes("GET "+path+(radio ? " HTTP/1.1" : " HTTP/1.0")+"\r\nHost: "+authority+
                            (radio ? "\r\nIcy-MetaData: 1" : "")+
                            "\r\nUser-Agent: ZiFi (ZX Evo)\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n");
                        stream.Write(request,0,request.Length);
                        int end,buffered;
                        if (!Header(stream,bytes,out end,out buffered) || cancelled || Finished) return;
                        string[] lines = ResponseLines(bytes,end-4,radio);
                        int code;
                        if (lines[0].Length < 12 ||
                            !(lines[0].StartsWith("HTTP/1.0 ",StringComparison.Ordinal) ||
                              lines[0].StartsWith("HTTP/1.1 ",StringComparison.Ordinal)) ||
                            !int.TryParse(lines[0].Substring(9,3),NumberStyles.None,CultureInfo.InvariantCulture,out code) ||
                            code < 200 || code > 599) return;
                        string location = null;
                        uint length = 0;
                        bool known = false, encoded = false, chunked = false;
                        for (int i=1;i<lines.Length;i++)
                        {
                            int colon = lines[i].IndexOf(':');
                            if (colon < 1) return;
                            string key=lines[i].Substring(0,colon).Trim();
                            string value=lines[i].Substring(colon+1).Trim();
                            if (key.Equals("Content-Length",StringComparison.OrdinalIgnoreCase))
                            {
                                if (known || !uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out length)) return;
                                known = true;
                            }
                            if (key.Equals("Location",StringComparison.OrdinalIgnoreCase)) location=value;
                            if (key.Equals("Transfer-Encoding",StringComparison.OrdinalIgnoreCase) &&
                                !value.Equals("identity",StringComparison.OrdinalIgnoreCase))
                            {
                                if (radio && !chunked && value.Equals("chunked",StringComparison.OrdinalIgnoreCase))
                                    chunked=true;
                                else encoded=true;
                            }
                        }
                        if (code==301 || code==302 || code==303 || code==307 || code==308)
                        {
                            Uri target;
                            var current=new Uri((tls?"https://":"http://")+authority+path);
                            if (string.IsNullOrEmpty(location) || !Uri.TryCreate(current,location,out target) ||
                                target.UserInfo.Length!=0 || !(target.Scheme=="https" || (!tls && target.Scheme=="http"))) return;
                            // Connect validates the new endpoint on every hop.
                            tls=target.Scheme=="https";
                            host=target.DnsSafeHost;
                            port=target.Port;
                            path=target.PathAndQuery;
                            continue;
                        }
                        if (encoded) return; // Chunked decoding is restricted to radio.
                        if (radio)
                        {
                            HttpStatus=code;
                            if (code==200 && !(chunked && known))
                            {
                                socket.ReceiveTimeout=15000;
                                ReadRadio(stream,bytes,end,buffered,lines,chunked,known ? (long)length : long.MaxValue);
                            }
                            return;
                        }
                        if (code==204 || code==304) { known=true; length=0; }
                        HttpStatus=code;
                        HttpLength=length;
                        ShortBody=known && length>0;
                        opened=true;
                        long left=known ? (long)length : long.MaxValue;
                        int first=(int)Math.Min(left,buffered-end);
                        if (first>0) Append(bytes,end,first);
                        left-=first;
                        socket.ReceiveTimeout=30000;
                        while (left>0 && !cancelled)
                        {
                            int room=Capacity-Available;
                            if (room==0) { Thread.Sleep(10); continue; }
                            int n=stream.Read(bytes,0,(int)Math.Min(left,room));
                            if (n==0) return;
                            Append(bytes,0,n);
                            left-=n;
                        }
                        ShortBody=known && left>0;
                        return;
                    }
                }
            }
        }
    }
}
