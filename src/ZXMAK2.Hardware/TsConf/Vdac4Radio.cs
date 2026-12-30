using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Player
    {
        private sealed class Station
        {
            internal Uri Address;
            internal string Title;
        }

        // All of this state belongs to the VM thread. Workers only publish
        // bytes and immutable strings through their own connection object.
        private sealed class Radio
        {
            internal readonly List<Station> Stations = new List<Station>();
            internal readonly byte[] Bytes = new byte[8192];
            internal readonly Stopwatch Time = Stopwatch.StartNew();
            internal ZiFiConnection Link;
            internal long Retry, ShowListUntil;
            internal int At, Used, Skipped;
            internal string Text="", Name="";
            internal bool Changed;
            internal int Pending { get { return Used + (Link==null ? 0 : Link.Available); } }
            internal void Message(string value)
            {
                if (Text!=value) { Text=value; Changed=true; }
            }
        }

        private Radio radio;
        private ZiFiMode networkMode;
        internal bool IsRadio { get { return radio!=null; } }
        internal ZiFiMode Network
        {
            get { return networkMode; }
            set
            {
                if (value==networkMode) return;
                if (radio!=null || kind==13) Stop();
                networkMode=value;
            }
        }

        private bool LoadRadio(byte[] data)
        {
            var list=new Radio();
            string title="";
            string text=ZiFiConnection.RadioText(data,0,data.Length).TrimStart('\ufeff');
            foreach (string row in text.Split('\r','\n'))
            {
                string line=row.Trim(' ','\t');
                if (line.Length==0) continue;
                if (line.StartsWith("#EXTINF:",StringComparison.OrdinalIgnoreCase))
                {
                    int comma=line.IndexOf(',');
                    title=comma<0 ? "" : line.Substring(comma+1).Trim();
                    if (title.Length>=2 && title[0]=='(' && title[title.Length-1]==')')
                        title=title.Substring(1,title.Length-2);
                    foreach (string suffix in new[]{" - www."," - http"})
                    {
                        int cut=title.IndexOf(suffix,StringComparison.Ordinal);
                        if (cut>=0) title=title.Substring(0,cut);
                    }
                    if (title.Length>63) title=title.Substring(0,63);
                    continue;
                }
                if (line[0]=='#') continue;
                Uri url;
                if (line.Length<256 && (line.StartsWith("http://",StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("https://",StringComparison.OrdinalIgnoreCase)) &&
                    line.IndexOfAny(new[]{'\0','\\'})<0 && Uri.TryCreate(line,UriKind.Absolute,out url) &&
                    url.UserInfo.Length==0 && url.HostNameType!=UriHostNameType.IPv6 && url.Port>0)
                {
                    list.Stations.Add(new Station { Address=url, Title=title });
                    if (list.Stations.Count==64) break;
                }
                title="";
            }
            if (list.Stations.Count==0) return false;
            radio=list;
            info[6]=list.Stations.Count;
            chunk=new uint[1152];
            State=1;
            BeginStation();
            return true;
        }

        private void CloseRadio()
        {
            if (radio!=null && radio.Link!=null) radio.Link.Cancel();
            radio=null;
        }

        private void EndStation()
        {
            if (radio.Link!=null) radio.Link.Cancel();
            threshold=4;
            radio.Link=null;
            if (decoder!=null) decoder.Dispose();
            decoder=null;
            radio.Skipped=radio.Used=0;
            radio.Name="";
            Pcm=null;
            Dac.Clear();
            haveFirst=haveNext=failed=Decoded=false;
            bufferAt=bufferCount=phase=Rate=Channels=decodedSeconds=info[4]=0;
            sourceIndex=0;
            radio.Changed=true;
        }

        private void BeginStation()
        {
            threshold=4; // seconds, not bytes, for this source
            radio.Retry=long.MaxValue;
            if (networkMode==ZiFiMode.Off) { radio.Message("Network off"); return; }
            radio.Link=ZiFiConnection.StartRadio(networkMode,radio.Stations[radio.At].Address);
            if (radio.Link==null) { RetryRadio(true); return; }
            radio.Message("Connecting...");
        }

        private void RetryRadio(bool rejected)
        {
            EndStation();
            radio.Message(rejected ? "Stream unavailable" : "Connection lost...");
            radio.Retry=radio.Time.ElapsedMilliseconds+(rejected ? 15000 : 3000);
        }

        private bool ChangeStation(int delta)
        {
            EndStation();
            int n=radio.Stations.Count;
            info[5]=radio.At=((radio.At+delta)%n+n)%n;
            radio.ShowListUntil=radio.Time.ElapsedMilliseconds+10000;
            BeginStation();
            return true;
        }

        private bool RadioReady()
        {
            if (radio.Link==null && radio.Time.ElapsedMilliseconds>=radio.Retry) BeginStation();
            var link=radio.Link;
            if (link==null) return false;
            if (!link.Opened)
            {
                if (link.Finished) RetryRadio(link.Rejected || link.HttpStatus>=400 && link.HttpStatus<500);
                return false;
            }
            if (threshold>0)
            {
                int kbps=link.RadioKbps>0 ? link.RadioKbps : (info[4]>0 ? info[4] : 192);
                radio.Name=link.RadioName;
                radio.Message("Buffering...");
                if (radio.Pending<Math.Min(512*1024,threshold*125*kbps) && !link.Finished) return false;
                if (radio.Pending<4) { RetryRadio(false); return false; }
                if (decoder==null)
                {
                    decoder=new Source(13,"MP3",new byte[4],null);
                    if (decoder.IsInvalid) { RetryRadio(true); return false; }
                }
                threshold=0;
                radio.Changed=true;
            }
            radio.Message(link.RadioSong);
            return true;
        }

        private int ReadRadioFrame()
        {
            var buf=radio.Bytes;
            // Keep a bounded amount of work even for malformed streams.
            for (int attempt=0;attempt<2;attempt++)
            {
                radio.Used+=radio.Link.Take(buf,buf.Length-radio.Used,radio.Used);
                if (radio.Used<4) break;
                int n=decoder.RadioFrame(buf,radio.Used,chunk,info);
                int consumed=info[2];
                if (n<0 || consumed<0 || consumed>radio.Used) return -1;
                if (consumed==0) break;
                radio.Used-=consumed;
                Buffer.BlockCopy(buf,consumed,buf,0,radio.Used);
                if (n>0)
                {
                    radio.Skipped=0;
                    if (!Decoded) radio.Changed=true;
                    return n;
                }
                radio.Skipped+=consumed;
                if (radio.Skipped>=128*1024) return -1;
            }
            return 0;
        }

        private void RadioEmpty()
        {
            if (failed || (radio.Link.Finished && radio.Link.Available==0))
            {
                if (failed) Errors++;
                RetryRadio(failed);
                return;
            }
            if (Decoded) Underruns++;
            threshold=Decoded ? 6 : 4;
        }

        private static int RadioField(byte[] reply,int p,string value,int limit,bool padding)
        {
            if (value.Length>limit) value=value.Substring(0,limit);
            byte[] text=Encoding.GetEncoding(866).GetBytes(value);
            foreach (byte ch in text) reply[p++]=ch<32 ? (byte)32 : ch;
            if (padding)
            {
                for (int i=text.Length;i<limit;i++) reply[p++]=32;
            }
            else reply[p++]=0;
            return p;
        }

        internal int RadioTags(byte[] reply)
        {
            if (radio==null) return 5;
            Station item=radio.Stations[radio.At];
            string title=item.Title!="" ? item.Title : radio.Name!="" ? radio.Name : item.Address.AbsoluteUri;
            int p=RadioField(reply,0,title,48,false);
            p=RadioField(reply,p,radio.Text,48,false);
            p=RadioField(reply,p,"Station "+(radio.At+1)+" of "+radio.Stations.Count,23,false);
            reply[p++]=0;
            reply[p++]=0;
            string format=Decoded ? string.Format(CultureInfo.InvariantCulture,
                "MP3  {0} kbps  {1:0.#} kHz  {2}",Bitrate,Rate/1000.0,Channels==1 ? "mono" : "stereo") : "";
            radio.Changed=false;
            return RadioField(reply,p,format,63,false);
        }

        internal int RadioView(byte[] reply)
        {
            if (radio==null || radio.Time.ElapsedMilliseconds>=radio.ShowListUntil) return 6;
            reply[0]=3;
            int firstRow=Math.Max(0,Math.Min(radio.At-3,radio.Stations.Count-7));
            int p=6;
            for (int i=firstRow;i<firstRow+7;i++)
            {
                if (i!=firstRow) reply[p++]=13;
                bool selected=i==radio.At;
                if (selected) reply[p++]=6;
                reply[p++]=(byte)(selected ? 6 : 7);
                string line="";
                if (i<radio.Stations.Count)
                {
                    Station item=radio.Stations[i];
                    line=(selected ? ">" : " ")+(i+1).ToString().PadLeft(3)+". "+
                         (item.Title!="" ? item.Title : item.Address.AbsoluteUri);
                }
                p=RadioField(reply,p,line,63,true);
            }
            reply[p++]=0;
            return p;
        }
    }
}
