using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // FT81x programming guide 5.19..22. VDAC4's VIDEO FPGA core has
        // different buffers, commands and timing, and does not enter here.
        private const int PlayVideo=0x3a, VideoStart=0x40, VideoFrame=0x41;
        private const int NoDl=2, NoTear=4, FullScreen=8, MediaFifo=16, WithSound=32, Overlay=128;
        private Avi video;
        private int videoOp, videoDst, videoResult;
        private long videoAt=long.MaxValue, videoClock, videoFraction;
        private bool waitForBlank, videoEnd;
        private VideoPcm videoSound;

        private void ResetVideo()
        {
            video=null;
            videoOp=0;
            videoAt=long.MaxValue;
            videoClock=videoFraction=0;
            waitForBlank=videoEnd=false;
            if (videoSound!=null)
            {
                videoSound=null;
                ScheduleAudio();
            }
        }

        private bool VideoRange(int p,int n)
        {
            return Inside(p,n,ram.Length) && (!video.Media || p+n<=mediaBase || p>=mediaBase+mediaSize);
        }

        private void BeginVideo(int op,int a,int b)
        {
            if (op==VideoFrame)
            {
                if (video==null || video.Width==0 || !VideoRange(a,video.FrameBytes) ||
                    !VideoRange(b,4) || (a&1)!=0 || (b&3)!=0 ||
                    (b<a+video.FrameBytes && b+4>a))
                { fault=true; return; }
                videoDst=a;
                videoResult=b;
            }
            else
            {
                ResetVideo();
                int options=op==PlayVideo ? a : 0;
                bool media=op==VideoStart || (options&MediaFifo)!=0;
                if (media && mediaSize==0) { fault=true; return; }
                video=new Avi(options,media);
                videoDst=0;
            }
            videoOp=op;
        }

        private void VideoList()
        {
            int options=video.Options;
            if ((options&NoDl)!=0) return;
            bool overlay=(options&Overlay)!=0;
            if (!overlay) dlBytes=0;
            int w=video.Width,h=video.Height, pitch=w*2;
            int outW=w,outH=h,x=0,y=0;
            if ((options&FullScreen)!=0)
            {
                int sw=R(0x34)&2047, sh=R(0x48)&2047;
                if ((reg[0x58]&2)!=0) { int tmp=sw; sw=sh; sh=tmp; }
                if (sw==0 || sh==0) throw new InvalidDataException();
                outW=Math.Max(1,Math.Min(sw,sh*w/h));
                outH=Math.Max(1,Math.Min(sh,sw*h/w));
                x=(sw-outW)/2;
                y=(sh-outH)/2;
            }
            // Use an ordinary list and RAM_G. Snapshots, tags and rotations
            // then see the very same pixels as the display.
            if (overlay) Emit(0x22000000);
            Emit(0x05000000 | scratchHandle);
            Emit(0x01000000);
            Emit(0x28000000 | ((pitch>>8)&12) | ((h>>9)&3));
            Emit(0x07380000 | ((pitch&1023)<<9) | (h&511));
            Emit(0x29000000 | ((outW>>7)&12) | ((outH>>9)&3));
            Emit(0x08000000 | ((outW&511)<<9) | (outH&511));
            if (!overlay) Emit(0x26000007);
            if ((options&FullScreen)!=0)
            {
                Emit(0x15000000 | Math.Min(65535,(256*w+outW/2)/outW));
                Emit(0x19000000 | Math.Min(65535,(256*h+outH/2)/outH));
            }
            Emit(0x1f000001);
            if (x==0 && y==0) Emit(unchecked((int)0x80000000) | (scratchHandle<<7));
            else
            {
                Emit(0x27000000);
                Emit(0x40000000 | (x<<15) | y);
            }
            if (overlay) { Emit(0x21000000); Emit(0x23000000); }
            Emit(0);
            if (!fault && videoOp==PlayVideo) RequestSwap(2);
        }

        private void StoreVideoFrame()
        {
            if (video.Size!=0)
            {
                int w,h;
                bool injected;
                byte[] rgb=MotionJpeg(video.Data,video.Size,out w,out h,out injected);
                if (w!=video.Width || h!=video.Height || rgb.Length!=w*h*3)
                    throw new InvalidDataException();
                for (int i=0,p=videoDst;i<rgb.Length;i+=3)
                {
                    int color=((rgb[i]&248)<<8) | ((rgb[i+1]&252)<<3) | (rgb[i+2]>>3);
                    ram[p++]=(byte)color;
                    ram[p++]=(byte)(color>>8);
                }
            }
            if (videoOp==VideoFrame)
            {
                // BRT_AN_088 5.22 specifies a boolean, even though some
                // software models report remaining bytes for non-final frames.
                Put(ram,videoResult,video.Index<video.Frames ? 1 : 0);
            }
            InvalidatePixels();
            dirty=true;
        }

        private long VideoBoundary(long when)
        {
            if ((video.Options&NoTear)==0 || frameUnits==0 || sleeping) return when;
            long activeEnd=((R(0x44)&4095)+(R(0x48)&4095))*lineUnits;
            if (activeEnd<=0 || activeEnd>frameUnits) activeEnd=frameUnits;
            long pos=(phase+((when-rasterBase)%frameUnits)*mhz)%frameUnits;
            if (pos>=activeEnd) return when;
            return when+(activeEnd-pos+mhz-1)/mhz;
        }

        private void AdvanceVideo(long time)
        {
            // Clocked only while PLAYVIDEO is waiting. A large debugger jump
            // is bounded by the bytes actually committed in the two FIFOs.
            while (!fault && videoAt!=long.MaxValue && time>=videoAt)
            {
                long t=videoAt;
                videoAt=long.MaxValue;
                if (t>=nextAudio) AdvanceAudio(t);
                if (t>=deadline || t>=flagAt) AdvanceRaster(t);
                at=t;
                Pump();
                // FinishAudio releases the output once per TS frame. When a
                // debugger skips many frames, repeatedly trying to drain a
                // full ring cannot make progress until that handoff occurs.
                if (videoAt<=time && videoSound!=null && (videoEnd || videoSound.HasInput)
                    && (sleeping || audioPos>=frameSamples))
                {
                    videoAt=AfterVideoTick(time,TsRenderer.FrameClocks);
                    break;
                }
            }
            if (fault) ResetVideo();
        }

        private static long AfterVideoTick(long time,long delay)
        {
            return time>long.MaxValue-delay ? long.MaxValue : time+delay;
        }

        private bool CompleteVideo(bool keepDecoder)
        {
            if (keepDecoder) videoOp=0;
            else ResetVideo();
            rd=(rd+4)&4095;
            return true;
        }

        // Consume up to the next missing input word, frame deadline or command
        // boundary. No waits or host clock calls from the emulation thread.
        private bool ConsumeVideo()
        {
            try
            {
                while (!fault)
                {
                    if (videoSound!=null && videoSound.HasInput)
                    {
                        bool room=videoSound.Feed(ram);
                        if (!room || video.Index!=0 || videoEnd) StartVideoSound();
                        if (!room)
                        {
                            videoAt=AfterVideoTick(at,TsRenderer.FrameClocks);
                            return false;
                        }
                    }
                    if (videoEnd)
                    {
                        if (videoSound!=null && videoSound.Count!=0)
                        {
                            StartVideoSound();
                            videoAt=AfterVideoTick(at,TsRenderer.FrameClocks);
                            return false;
                        }
                        return CompleteVideo(false);
                    }
                    var step=waitForBlank ? Avi.Event.Frame : video.Read(this);
                    switch (step)
                    {
                        case Avi.Event.NeedInput: return false;
                        case Avi.Event.Header:
                            if (videoOp==PlayVideo && !VideoRange(0,video.FrameBytes+
                                ((video.Options&WithSound)!=0 ? 32768 : 0))) throw new InvalidDataException();
                            VideoList();
                            if (videoOp==VideoStart) return CompleteVideo(true);
                            break;
                        case Avi.Event.Audio:
                            videoSound=video.Audio;
                            videoSound.Begin(video.Data,video.Size);
                            break;
                        case Avi.Event.Frame:
                            if (videoOp==VideoFrame)
                            {
                                StoreVideoFrame();
                                return CompleteVideo(video.Index<video.Frames);
                            }
                            if (!waitForBlank)
                            {
                                videoClock=videoClock==0 || at-videoClock>TsRenderer.FrameClocks ? at : videoClock;
                                long blank=VideoBoundary(at);
                                if (blank>at)
                                {
                                    videoAt=blank;
                                    waitForBlank=true;
                                    return false;
                                }
                            }
                            waitForBlank=false;
                            StoreVideoFrame();
                            StartVideoSound();
                            // Carry sub-clock remainder. One host second is 50
                            // TS frames, independently of the selected CPU turbo.
                            videoFraction+=(long)video.Period*TsRenderer.FrameClocks*50;
                            videoClock=AfterVideoTick(videoClock,videoFraction/1000000);
                            videoFraction%=1000000;
                            videoAt=Math.Max(at+1,videoClock);
                            return false;
                        case Avi.Event.End:
                            videoEnd=true;
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException ||
                ex is InvalidOperationException || ex is IndexOutOfRangeException || ex is OverflowException ||
                ex is ExternalException || ex is NotSupportedException)
            {
                fault=true;
            }
            ResetVideo();
            return false;
        }
    }
}
