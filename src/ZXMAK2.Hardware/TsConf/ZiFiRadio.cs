using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Globalization;

namespace ZXMAK2.Hardware.TsConf
{
    // Radio is an HTTP consumer, not a second network policy. The worker keeps
    // chunk boundaries and ICY metadata out of the compressed audio mailbox.
    internal sealed partial class ZiFiConnection
    {
        private readonly bool radio, secureRadio;
        private volatile string song = "";
        internal string RadioSong { get { return song; } }
        internal string RadioName { get; private set; }
        internal int RadioKbps { get; private set; }
        internal bool Rejected { get; private set; }

        internal static ZiFiConnection StartRadio(ZiFiMode mode,Uri station)
        {
            if (mode == ZiFiMode.Off || station.UserInfo.Length != 0 ||
                (station.Scheme!="http" && station.Scheme!="https") || !SafePath(station.PathAndQuery))
                return null;
            return StartCore(mode,station.DnsSafeHost,station.Port,station.PathAndQuery,8000,true,station.Scheme=="https");
        }

        internal static string RadioText(byte[] input,int start,int length)
        {
            try { return new UTF8Encoding(false,true).GetString(input,start,length); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(1251).GetString(input,start,length); }
        }

        private void UpdateTitle(byte[] bytes,int size)
        {
            string tag=RadioText(bytes,0,size);
            int i=tag.IndexOf("StreamTitle='",StringComparison.OrdinalIgnoreCase);
            if (i<0) return;
            i+=13;
            int end=tag.IndexOf("';",i,StringComparison.Ordinal);
            if (end>=i) song=tag.Substring(i,Math.Min(256,end-i));
        }

        private void ReadRadio(Stream stream,byte[] buf,int at,int end,string[] lines,bool chunks,long left)
        {
            int interval=0;
            RadioName="";
            for (int i=1;i<lines.Length;i++)
            {
                int colon=lines[i].IndexOf(':');
                string key=lines[i].Substring(0,colon).Trim().ToLowerInvariant();
                string value=lines[i].Substring(colon+1).Trim();
                int n;
                if (key=="icy-name") RadioName=value;
                if (key=="icy-br" && int.TryParse(value,out n) && n>0 && n<=1024) RadioKbps=n;
                if (key=="icy-metaint" && (!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,
                    out interval) || interval<0)) return;
                if (key=="content-encoding" && !value.Equals("identity",StringComparison.OrdinalIgnoreCase)) return;
                if (key=="content-type")
                {
                    string type=value.Split(';')[0].Trim().ToLowerInvariant();
                    if (type!="" && type!="audio/mpeg" && type!="audio/mp3" && type!="audio/x-mp3" &&
                        type!="audio/mpeg3" && type!="application/octet-stream") { Rejected=true; return; }
                }
            }

            opened=true;
            byte[] metadata=interval==0 ? null : new byte[255*16];
            int audio=interval, metaSize=0, metaAt=0, inChunk=0;
            var line=new StringBuilder(32);
            bool trailer=false;
            long active=timer.ElapsedMilliseconds;
            while (!cancelled && left>0)
            {
                if (Available==Capacity)
                {
                    Thread.Sleep(10);
                    active=timer.ElapsedMilliseconds;
                    continue;
                }
                if (at==end)
                {
                    end=stream.Read(buf,0,buf.Length);
                    if (end==0) return;
                    at=0;
                }
                if (timer.ElapsedMilliseconds-active>15000) return;
                if (chunks && inChunk==0)
                {
                    // After payload, first consume the separating CRLF. Size
                    // lines and data are allowed to straddle any socket read.
                    byte ch=buf[at++];
                    if (ch!=10)
                    {
                        if (line.Length>=256) return;
                        line.Append((char)ch);
                        continue;
                    }
                    if (line.Length==0 || line[line.Length-1]!=13) return;
                    if (trailer)
                    {
                        if (line.Length!=1) return;
                        trailer=false;
                    }
                    else
                    {
                        string digits=line.ToString(0,line.Length-1).Split(';')[0];
                        if (!int.TryParse(digits,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out inChunk)
                            || inChunk<=0) return;
                        trailer=true;
                    }
                    line.Length=0;
                    continue;
                }
                int take=(int)Math.Min(end-at,left);
                if (chunks) take=Math.Min(take,inChunk);
                if (interval!=0 && audio==0)
                {
                    if (metaSize==0)
                    {
                        metaSize=buf[at]*16;
                        take=1;
                        if (metaSize==0) audio=interval;
                    }
                    else
                    {
                        take=Math.Min(take,metaSize-metaAt);
                        Buffer.BlockCopy(buf,at,metadata,metaAt,take);
                        metaAt+=take;
                        if (metaAt==metaSize)
                        {
                            UpdateTitle(metadata,metaSize);
                            metaSize=metaAt=0;
                            audio=interval;
                        }
                    }
                }
                else
                {
                    take=Math.Min(take,Capacity-Available);
                    if (interval!=0) { take=Math.Min(take,audio); audio-=take; }
                    Append(buf,at,take);
                    active=timer.ElapsedMilliseconds;
                }
                at+=take;
                left-=take;
                if (chunks) inChunk-=take;
            }
        }
    }
}
