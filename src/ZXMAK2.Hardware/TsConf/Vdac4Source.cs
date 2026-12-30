using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Player
    {
        // Each instance owns its decoder and copies of the input. The original
        // source ABI has one host table, so calls to that table are serialized.
        private sealed class Source : SafeHandleZeroOrMinusOneIsInvalid
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
            private static extern IntPtr GetProcAddress(IntPtr library, string name);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate IntPtr OpenFn(int kind, string ext, [In] byte[] bytes, int size, [In] byte[] bank, int length);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int PullFn(Source decoder, [Out] uint[] pcm, [Out] int[] info);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int SeekFn(Source decoder, int delta);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int FlagsFn(Source decoder);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate void CloseFn(IntPtr decoder);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int FeedFn(Source decoder,[In] byte[] bytes,int size,[Out] uint[] pcm,[In,Out] int[] info);
            private static readonly FeedFn feed;
            internal static bool SupportsRadio { get { return feed!=null; } }
            internal int RadioFrame(byte[] bytes,int size,uint[] samples,int[] meta)
            {
                lock (gate) return feed(this,bytes,size,samples,meta);
            }
            private static readonly object gate = new object();
            private static readonly OpenFn open;
            private static readonly PullFn pull;
            private static readonly SeekFn seek;
            private static readonly CloseFn close;
            private static readonly FlagsFn flags;
            internal static readonly bool Ready;
            static Source()
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Lib","Native","vdac4_player.dll");
                if (!File.Exists(path)) return;
                IntPtr lib = LoadLibraryExW(path,IntPtr.Zero,0x800);
                if (lib == IntPtr.Zero) return;
                var a = GetProcAddress(lib,"zx_open_v1");
                var b = GetProcAddress(lib,"zx_pull_v1");
                var c = GetProcAddress(lib,"zx_seek_v1");
                var d = GetProcAddress(lib,"zx_close_v1");
                if (a == IntPtr.Zero || b == IntPtr.Zero || c == IntPtr.Zero || d == IntPtr.Zero) return;
                open = (OpenFn)Marshal.GetDelegateForFunctionPointer(a,typeof(OpenFn));
                pull = (PullFn)Marshal.GetDelegateForFunctionPointer(b,typeof(PullFn));
                seek = (SeekFn)Marshal.GetDelegateForFunctionPointer(c,typeof(SeekFn));
                close = (CloseFn)Marshal.GetDelegateForFunctionPointer(d,typeof(CloseFn));
                var e = GetProcAddress(lib,"zx_flags_v1");
                if (e == IntPtr.Zero) return;
                flags = (FlagsFn)Marshal.GetDelegateForFunctionPointer(e,typeof(FlagsFn));
                var f = GetProcAddress(lib,"zx_radio_v1");
                if (f!=IntPtr.Zero) feed=(FeedFn)Marshal.GetDelegateForFunctionPointer(f,typeof(FeedFn));
                Ready = true;
            }
            internal Source(int kind, string ext, byte[] bytes, byte[] bank) : base(true)
            {
                lock (gate) SetHandle(open(kind,ext,bytes,bytes.Length,bank,bank == null ? 0 : bank.Length));
            }
            internal int Flags { get { lock (gate) return flags(this); } }
            internal int Read(uint[] samples, int[] info) { lock (gate) return pull(this,samples,info); }
            internal bool Step(int amount) { lock (gate) return seek(this,amount) != 0; }
            protected override bool ReleaseHandle() { lock (gate) close(handle); return true; }
        }

        private Source decoder;
        private byte[] file, resource;
        private string extension;
        private int kind, decodedSeconds, bufferAt, bufferCount;
        private readonly int[] info = new int[10];
        private uint[] chunk;
        private uint first, next;
        private long sourceIndex;
        private bool haveFirst, haveNext, failed;
        internal int SourceFlags
        {
            get { return (radio != null && radio.Changed ? 32 : 0) | (Decoded && Rate > 65535 ? 128 : 0) | (kind == 7 && decoder != null ? decoder.Flags : 0); }
        }
        internal int Format { get { return kind == 0 || kind > 10 ? 1 : kind; } }
        internal int Info(int index) { return info[index]; }

        private void CloseDecoder()
        {
            CloseRadio();
            if (decoder != null) decoder.Dispose();
            decoder = null;
            file = resource = null;
            bufferAt = bufferCount = 0;
            haveFirst = haveNext = failed = false;
            sourceIndex = 0;
        }

        internal bool OpenSource(Vdac4Modules modules, byte[] frame, int n, uint length)
        {
            Array.Clear(info,0,info.Length);
            bool whole = n == 8 && (frame[4] == 128 || frame[4] == 192);
            if (!whole && (n < 9 || frame[4] != 0 || (n != 9 && (frame[9]&8) == 0))) return false;
            extension = System.Text.Encoding.ASCII.GetString(frame,whole ? 9 : 10,3).TrimEnd('\0',' ').ToUpperInvariant();
            if (!whole && extension == "WAV") return modules.Find("MP3.ELF") != null && Open(length);
            if (length < 16 || length > (whole ? 6 : 32)*1024*1024 || !Source.Ready) return false;
            string module;
            int id;
            switch (extension)
            {
                case "M3U":
                    if (length>256*1024 || !Source.SupportsRadio) return false;
                    id=13; module="MP3"; break;
                case "MP3": if (length < 128) return false; id=1; module="MP3"; break;
                case "OGG": case "OGA": id=11; module="OGG"; break;
                case "FLA": id=12; module="FLAC"; break;
                case "MOD": if (length < 1084) return false; id=2; module="TRACKER"; break;
                case "XM": if (length < 80) return false; id=3; module="TRACKER"; break;
                case "S3M": if (length < 96) return false; id=4; module="TRACKER"; break;
                case "IT": if (length < 192) return false; id=5; module="TRACKER"; break;
                case "MID": case "KAR": case "RMI": id=6; module="MIDI"; break;
                case "VGM": case "VGZ": case "DRO": case "IMF": case "WLF": case "MWM": case "MFM":
                    id=7; module="OPL"; break;
                case "SAA": case "COP": id=8; module="SAA"; break;
                case "AS0": case "ASC": case "FTC": case "GTR": case "PSC": case "PSM":
                case "PT1": case "PT2": case "PT3": case "SQT": case "ST3": case "STC":
                case "STP": case "TS": case "TFC": case "TFD": case "MTC":
                    id=9; module="TSFM"; break;
                case "SID": id=10; module="SID"; break;
                default: return false;
            }
            if (whole != (id>=2 && id<=10 || id==13) || (frame[4]==192) != (id==6) ||
                modules.Find(module+".ELF")==null) return false;
            if (id==6)
            {
                var bank = modules.Find("MIDI.SF2");
                if (bank == null) return false;
                resource = bank.Resource;
            }
            if (id==7)
            {
                var rom = modules.Find("YRW801.ROM");
                if (rom != null) resource = rom.Resource;
            }
            file = new byte[length];
            total = length;
            kind = id;
            State = whole ? 5 : 1;
            threshold = 1;
            return true;
        }

        // File codecs consume a bounded snapshot. M3U holds only the station list.
        // Receive exactly the announced file, excluding the last DMA padding.
        private byte Append(byte[] data,int offset,int length)
        {
            if (file == null || length <= 0 || length > total-received) return 2;
            Buffer.BlockCopy(data,offset,file,(int)received,length);
            received += length;
            if (received == total)
            {
                if (kind==13)
                {
                    bool ok=LoadRadio(file);
                    file=null;
                    if (!ok) { Finish(true); return 2; }
                    return 1;
                }
                decoder = new Source(kind,extension,file,resource);
                file = resource = null;
                if (decoder.IsInvalid) { Finish(true); return 2; }
                if (chunk == null) chunk = new uint[1024];
                State = 1;
                threshold = 0;
            }
            return 1;
        }

        internal bool Step(int amount)
        {
            if (radio!=null) return ChangeStation(amount);
            if (decoder == null || Format == 1 || !decoder.Step(amount)) return false;
            bufferAt = bufferCount = phase = 0;
            haveFirst = haveNext = false;
            sourceIndex = 0;
            Dac.Clear();
            Pcm = null;
            return true;
        }

        private bool ReadSample(out uint word)
        {
            word = 0;
            if (bufferAt >= bufferCount)
            {
                bufferCount = radio!=null ? ReadRadioFrame() : decoder.Read(chunk,info);
                bufferAt = 0;
                if (bufferCount <= 0) { failed = bufferCount < 0; return false; }
                Rate = info[0];
                Channels = info[1];
                if (radio==null)
                {
                    Errors = info[9];
                    decodedSeconds = Math.Max(0,info[2]/1000);
                }
            }
            word = chunk[bufferAt++];
            return true;
        }

        private void RenderSource(int sampleRate,int volume)
        {
            int frames = (sampleRate+25)/50;
            if (pcm == null || pcm.Length != frames) pcm = new uint[frames];
            if (!haveFirst)
            {
                haveFirst = ReadSample(out first);
                if (!haveFirst) { if (radio==null) Finish(true); else RadioEmpty(); return; }
                haveNext = ReadSample(out next);
            }
            int i=0;
            for (;i<frames && haveFirst;i++)
            {
                pcm[i]=Dac.Convert(first,haveNext ? next : first,sourceIndex,phase,Rate,sampleRate,volume);
                phase+=Rate;
                while (phase>=sampleRate && haveFirst)
                {
                    phase-=sampleRate;
                    sourceIndex++;
                    haveFirst=haveNext;
                    first=next;
                    if (haveFirst) haveNext=ReadSample(out next);
                }
            }
            if (i<frames) Array.Clear(pcm,i,frames-i);
            Decoded=true;
            Pcm=pcm;
            if (radio!=null)
            {
                decodedSeconds=(int)Math.Min(65535,sourceIndex/Rate);
                if (!haveFirst) RadioEmpty();
            }
            else if (!haveFirst) Finish(failed);
        }
    }
}
