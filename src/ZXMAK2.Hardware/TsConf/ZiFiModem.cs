using System;
using System.Globalization;
using System.Text;

namespace ZXMAK2.Hardware.TsConf
{
    // Single-link ESP8266 AT subset used by the ZiFi and AY-FI clients.
    // Association is virtual. No Wi-Fi credentials or host settings are needed.
    internal sealed class ZiFiModem
    {
        private const string Ok = "\r\nOK\r\n", Error = "\r\nERROR\r\n";
        private readonly ZiFiMode mode;
        private readonly byte[] line = new byte[512], output = new byte[8192], block = new byte[5760];
        private int length, tail, queued, position, associationMs;
        private bool overflow, echo, joined, passive, announced, connected, sending, closed;
        private byte[] payload;
        private ZiFiConnection link;
        private string remote;
        internal bool HasLink { get { return link != null || associationMs != 0; } }
        internal bool HasOutput { get { return queued != 0; } }

        internal ZiFiModem(ZiFiMode mode) { this.mode = mode; }

        private void Close()
        {
            if (link != null) link.Cancel();
            link = null;
            payload = null;
            connected = sending = announced = false;
            associationMs = 0;
            remote = null;
        }

        internal void Reset()
        {
            Close();
            Array.Clear(line,0,line.Length);
            length = position = tail = queued = 0;
            closed = overflow = passive = false;
            echo = joined = true;
        }

        internal byte Pop()
        {
            byte value = output[tail];
            tail = (tail+1) & (output.Length-1);
            queued--;
            return value;
        }

        private void Put(byte value)
        {
            if (queued >= output.Length) return;
            output[(tail+queued) & (output.Length-1)] = value;
            queued++;
        }

        private void Reply(string text)
        {
            for (int i=0; i<text.Length; i++) Put((byte)text[i]);
        }

        internal void Accept(byte value)
        {
            if (payload != null)
            {
                payload[position++] = value;
                if (position == payload.Length)
                {
                    sending = link != null && link.Send(payload);
                    payload = null;
                    if (!sending) Reply("\r\nSEND FAIL\r\n");
                }
                return;
            }
            if (value == 13) return;
            if (value != 10)
            {
                if (length == line.Length || value == 0) overflow = true;
                else line[length++] = value;
                return;
            }
            if (overflow) Reply(Error);
            else if (length > 0)
            {
                // Do not turn the quoted part of a join request into a string.
                int head = Array.IndexOf(line,(byte)'=',0,length);
                string name = Encoding.ASCII.GetString(line,0,head < 0 ? length : head).ToUpperInvariant();
                if (name == "AT+CWJAP" || name == "AT+CWJAP_CUR" || name == "AT+CWJAP_DEF")
                {
                    if (head < 0 || head+1 >= length) Reply(Error);
                    else
                    {
                        Close();
                        joined = false;
                        closed = false;
                        // Association and IP acquisition are separate events.
                        // Keep a short virtual DHCP interval, with no host Wi-Fi.
                        Reply("WIFI CONNECTED\r\n");
                        associationMs = 80;
                    }
                }
                else
                {
                    string command = Encoding.ASCII.GetString(line,0,length);
                    if (echo) Reply(command+"\r\n");
                    Command(name,head < 0 ? null : command.Substring(head+1));
                }
            }
            Array.Clear(line,0,length);
            length = 0;
            overflow = false;
        }

        private static bool Positive(string text, int limit, out int n)
        {
            return int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out n) && n > 0 && n <= limit;
        }

        private void Command(string name, string arg)
        {
            if (name == "AT+RST" && arg == null)
            {
                Reset();
                Reply(Ok+"\r\nready\r\nWIFI CONNECTED\r\nWIFI GOT IP\r\n");
                return;
            }
            if (name == "AT+CIPCLOSE" && arg == null)
            {
                if (link == null) { Reply(Error); return; }
                Close();
                closed = true;
                Reply("CLOSED\r\n"+Ok);
                return;
            }
            if (sending || link != null && !connected) { Reply("busy p...\r\n"); return; }
            int n;
            switch (name)
            {
                case "AT": if (arg != null) goto default; break;
                case "ATE0": case "ATE1": echo = name == "ATE1"; break;
                case "AT+GMR": Reply("AT version:ZXMAK2-Redux\r\nSDK version:emulated\r\n"); break;
                case "AT+CWMODE": case "AT+CWMODE_DEF": case "AT+CWMODE_CUR":
                    if (arg != "1") goto default;
                    break;
                case "AT+CWMODE?": Reply("+CWMODE:1\r\n"); break;
                case "AT+UART_CUR": if (arg != "115200,8,1,0,3" && arg != "115200,8,1,0,0") goto default; break;
                case "AT+CWAUTOCONN": case "AT+SLEEP": case "AT+CIPDINFO":
                case "AT+CIPMUX": case "AT+CIPMODE": if (arg != "0") goto default; break;
                case "AT+CIPMUX?": Reply("+CIPMUX:0\r\n"); break;
                case "AT+CIPMODE?": Reply("+CIPMODE:0\r\n"); break;
                case "AT+CWQAP":
                    Close();
                    joined = false;
                    Reply("WIFI DISCONNECT\r\n");
                    break;
                case "AT+CWJAP?": case "AT+CWJAP_CUR?": case "AT+CWJAP_DEF?":
                    Reply(joined ? "+CWJAP:\"Redux\",\"02:00:00:00:00:01\",1,-40\r\n" : "No AP\r\n");
                    break;
                case "AT+CIPSTA?": Reply("+CIPSTA:ip:\""+(joined ? "192.0.2.2" : "0.0.0.0")+"\"\r\n"); break;
                case "AT+CIFSR": Reply("+CIFSR:STAIP,\""+(joined ? "192.0.2.2" : "0.0.0.0")+"\"\r\n"); break;
                case "AT+CIPSTATUS":
                    Reply("STATUS:"+(connected ? "3" : !joined ? "5" : closed ? "4" : "2")+"\r\n");
                    if (connected) Reply("+CIPSTATUS:0,\"TCP\","+remote+",0,0\r\n");
                    break;
                case "AT+CIPSTART":
                    if (link != null) { Reply("ALREADY CONNECTED\r\n"+Error); return; }
                    if (!joined || arg == null) goto default;
                    var items = arg.Split(',');
                    if ((items.Length != 3 && items.Length != 4) || items[0] != "\"TCP\"" ||
                        items[1].Length < 3 || items[1][0] != '"' || items[1][items[1].Length-1] != '"' ||
                        !Positive(items[2],65535,out n)) goto default;
                    link = ZiFiConnection.Start(mode,items[1].Substring(1,items[1].Length-2),n);
                    if (link == null) goto default;
                    remote = items[1]+","+items[2];
                    closed = false;
                    return;
                case "AT+CIPSEND":
                    // Passive clients retain their unread bytes after the worker
                    // exits. A pending tail does not make the socket writable.
                    // Do not invite a binary payload that would become AT input.
                    if (!connected || link.Finished || !Positive(arg,2048,out n)) goto default;
                    payload = new byte[n];
                    position = 0;
                    Reply(Ok+">");
                    return;
                case "AT+CIPRECVMODE?":
                    if (arg != null) goto default;
                    Reply(passive ? "+CIPRECVMODE:1\r\n" : "+CIPRECVMODE:0\r\n");
                    break;
                case "AT+CIPRECVMODE":
                    if (arg != "0" && arg != "1") goto default;
                    passive = arg == "1";
                    announced = false;
                    break;
                case "AT+CIPRECVLEN?":
                    Reply("+CIPRECVLEN:"+(connected ? link.Available : 0)+",0,0,0,0\r\n");
                    break;
                case "AT+CIPRECVDATA":
                    if (!passive || !connected || !Positive(arg,block.Length,out n) ||
                        queued+64+n > output.Length) goto default;
                    n = link.Take(block,n);
                    if (n == 0) goto default;
                    Reply("+CIPRECVDATA:"+n+",");
                    for (int i=0; i<n; i++) Put(block[i]);
                    announced = false;
                    break;
                default: Reply(Error); return;
            }
            Reply(Ok);
        }

        // Guest and worker exchange data at most once per emulated ms.
        // Leave bytes in the socket mailbox while the guest drains the UART.
        internal void Pump()
        {
            if (associationMs > 0 && --associationMs == 0)
            {
                joined = true;
                Reply("WIFI GOT IP\r\n"+Ok);
            }
            if (link == null || queued > 4096) return;
            // Read the terminal flag before inspecting Opened/Sent. A worker
            // that finishes in between is picked up on the next poll.
            bool finished = link.Finished;
            if (!connected)
            {
                if (link.Opened)
                {
                    connected = true;
                    Reply("CONNECT\r\n"+Ok);
                }
                else if (finished)
                {
                    Close();
                    closed = true;
                    Reply(Error+"CLOSED\r\n");
                }
                return;
            }
            if (sending)
            {
                if (link.Sent) Reply("\r\nSEND OK\r\n");
                else if (finished) Reply("\r\nSEND FAIL\r\n");
                else return;
                sending = false;
            }
            if (payload != null)
            {
                if (!finished) return;
                // The server can close after '>' and before the guest has
                // supplied the full payload. Return to AT command parsing.
                // Keep incoming data until its normal active/passive drain.
                payload = null;
                position = 0;
                Reply("\r\nSEND FAIL\r\n");
            }
            int n = link.Available;
            if (n == 0 && finished)
            {
                Close();
                closed = true;
                Reply("CLOSED\r\n");
            }
            else if (n != 0 && passive && !announced)
            {
                Reply("\r\n+IPD,"+n+"\r\n");
                announced = true;
            }
            else if (n != 0 && !passive)
            {
                n = link.Take(block,Math.Min(1460,n));
                Reply("\r\n+IPD,"+n+":");
                for (int i=0; i<n; i++) Put(block[i]);
            }
        }
    }
}
