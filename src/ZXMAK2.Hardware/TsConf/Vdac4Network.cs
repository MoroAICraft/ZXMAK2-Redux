using System;
using System.Text;

namespace ZXMAK2.Hardware.TsConf
{
    // ESP32-S3 binary ZiFi commands. A separate client owns the AVR UART.
    // Called only on SPI traffic. Network workers never access the SPI state.
    internal sealed partial class Vdac4Esp
    {
        private ZiFiConnection net;
        private byte netPending;
        private bool hasNetworkTraffic;
        private static readonly byte[] VirtualConfig = {
            192,0,2,2, 255,255,255,0, 192,0,2,1, 192,0,2,1
        };

        private void CloseNetwork()
        {
            if (net != null) net.Cancel();
            net = null;
            netPending = 0;
        }

        internal void ResetNetwork()
        {
            if (!hasNetworkTraffic) return;
            CloseNetwork();
            // The previous client may have left an ACK, payload or partial
            // command. Never pass any of those bytes to the next program.
            hasNetworkTraffic = false;
            input.Clear();
            output.Clear();
            phase = size = expected = written = previousLength = remaining = 0;
            posted = outstanding = echoGood = putArmed = putGood = false;
            readComplete = writeComplete = gaveUp = false;
            Array.Clear(frame,0,frame.Length);
            Array.Clear(previous,0,previous.Length);
            Array.Clear(shared,0,60);
            shared[60] = 0x5a;
        }

        private void NetworkStatus(byte command, bool ok)
        {
            int length = command==0x14 ? 7 : command==0x20 ? 3 : 1;
            response[0]=(byte)(ok ? 1 : 0);
            if (!ok) Array.Clear(response,1,length-1);
            // A client can request the last error after closing the socket.
            if (command!=0x13)
                error = ok ? "" : owner.Network==ZiFiMode.Off ? "no wifi" : "net:failed";
            SendFrame(command==0x20 ? (byte)0xa1 : (byte)(command|0x80),length);
        }

        private bool PollNetwork()
        {
            byte command = netPending;
            if (command==0 || OutputSize-output.Count<12) return false;
            bool finished = net.Finished;
            bool ok = command==0x11 ? net.Sent : net.Opened;
            if (!ok && !finished) return false;
            netPending=0;
            if (command==0x14 && ok)
            {
                response[1]=(byte)net.HttpStatus;
                response[2]=(byte)(net.HttpStatus>>8);
                Put32(response,3,net.HttpLength);
            }
            if (command==0x20 && ok)
            {
                response[1]=(byte)net.ConnectMs;
                response[2]=(byte)(net.ConnectMs>>8);
            }
            if (!ok || command==0x20) CloseNetwork();
            NetworkStatus(command,ok);
            return true;
        }

        private bool HasSsid()
        {
            // Validate only the SSID length. Do not copy, persist or echo a
            // credential. Neither command changes the host Wi-Fi configuration.
            int end=size-1;
            if (frame[1]==1)
            {
                int sep=Array.IndexOf(frame,(byte)0,4,end-4);
                return sep>4 && sep<=36 && sep+1<end && frame[end-1]==0 && end-sep<=65;
            }
            for (int i=4; i<end;)
            {
                int e=i;
                while (e<end && frame[e]!=10 && frame[e]!=13 && frame[e]!=0) e++;
                while (i<e && (frame[i]==32 || frame[i]==9)) i++;
                if (e-i>5 && (frame[i]|32)=='s' && (frame[i+1]|32)=='s' &&
                    (frame[i+2]|32)=='i' && (frame[i+3]|32)=='d' && frame[i+4]==':')
                {
                    i+=5;
                    while (i<e && (frame[i]==32 || frame[i]==9)) i++;
                    return i<e && e-i<=32;
                }
                i=e+1;
            }
            return false;
        }

        private void StartNetwork(byte command)
        {
            int end=size-1;
            int zero=Array.IndexOf(frame,(byte)0,4,end-4);
            bool http=command==0x14;
            if (zero<0 && !http) zero=end;
            if (zero<=4 || zero-4>253) return;
            for (int i=4;i<zero;i++)
            {
                int c=frame[i];
                if (!(c>='0' && c<='9' || c>='A' && c<='Z' || c>='a' && c<='z' || c=='.' || c=='-')) return;
            }
            string host=Encoding.ASCII.GetString(frame,4,zero-4);
            int next=zero+1, port=80;
            string path=null;
            if (command!=0x20 && (http || next<end))
            {
                if (next+2>end) return;
                port=frame[next] | frame[next+1]<<8;
                next+=2;
            }
            if (http)
            {
                int limit=Array.IndexOf(frame,(byte)0,next,end-next);
                if (limit<0) limit=end;
                if (limit-next>=384) return;
                path=limit==next ? "/" : Encoding.ASCII.GetString(frame,next,limit-next);
            }
            net=ZiFiConnection.Start(owner.Network,host,port,path,command==0x20 ? 3000 : 10000);
            if (net!=null) netPending=command;
        }

        private void NetworkCommand(byte command)
        {
            hasNetworkTraffic=true;
            bool enabled=owner.Network!=ZiFiMode.Off;
            int length=size-5;
            if (command!=0x12) SendFrame(0xfe,0);
            switch(command)
            {
                case 1: case 3:
                    bool joined=enabled && HasSsid();
                    Array.Clear(frame,4,length);
                    Array.Clear(response,0,5);
                    if (joined)
                    {
                        response[0]=1;
                        Array.Copy(VirtualConfig,0,response,1,4);
                    }
                    error=joined ? "" : enabled ? "wifi payload" : "no wifi";
                    SendFrame((byte)(command|0x80),5);
                    return;
                case 0x21:
                    if (enabled) Array.Copy(VirtualConfig,response,16);
                    else Array.Clear(response,0,16);
                    SendFrame(0xa0,16);
                    return;
                case 0x22: // NTP unavailable. Do not set guest time from the PC.
                    SendFrame(0xa2,Text("00000000000000",0));
                    return;
                case 0x23:
                    response[0]=response[1]=0; // direct connection, no proxy
                    SendFrame(0xa3,2);
                    return;
                case 0x13:
                    CloseNetwork();
                    NetworkStatus(command,true);
                    return;
                case 0x12:
                    int wanted=length<2 ? 1023 : Math.Min(1023,Math.Max(1,frame[4]|frame[5]<<8));
                    bool finished=net==null || net.Finished;
                    int count=net==null || netPending!=0 ? 0 : net.Take(response,wanted,1);
                    // The client stops before consuming data when EOF is set.
                    // An empty read on a live connection means "try again".
                    bool eof=finished && count==0 && netPending==0;
                    if (eof)
                    {
                        if (net!=null && net.ShortBody) error="recv:short body";
                        CloseNetwork();
                    }
                    response[0]=(byte)(eof ? 1 : 0);
                    SendFrame(0x92,count+1);
                    return;
            }
            if (!enabled || netPending!=0) { NetworkStatus(command,false); return; }
            if (command==0x11)
            {
                if (net!=null && net.Opened && net.HttpStatus==0 && length>0)
                {
                    var bytes=new byte[length];
                    Array.Copy(frame,4,bytes,0,length);
                    if (net.Send(bytes)) { netPending=command; return; }
                }
            }
            else
            {
                CloseNetwork();
                StartNetwork(command);
                if (netPending!=0) return;
            }
            NetworkStatus(command,false);
        }
    }
}
