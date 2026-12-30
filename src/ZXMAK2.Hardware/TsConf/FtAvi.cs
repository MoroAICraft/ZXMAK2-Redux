using System;
using System.IO;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        // Incremental RIFF parser. Never seek the host filesystem or allocate
        // the size advertised for a movie. Only one encoded frame is staged.
        private sealed class Avi
        {
            private const int Riff=0x46464952, AviType=0x20495641, List=0x5453494c,
                Hdrl=0x6c726468, Avih=0x68697661, Strl=0x6c727473, Strh=0x68727473,
                Strf=0x66727473, Vids=0x73646976, Auds=0x73647561,
                Movi=0x69766f6d, Rec=0x20636572;
            public enum Event { NeedInput, Header, Frame, Audio, End }

            // AVI chunks are padded to two bytes. FIFO transactions are words.
            // Retain the unused bytes of a word across VIDEOFRAME requests.
            private int stash, left;
            private readonly byte[] header = new byte[56];
            private readonly int[] ends = new int[8], types = new int[8];
            private int depth, offset, collected, needed=12, kind, length, body, pad;
            private int currentStream=-1, pictureStream=-1, audioStream=-1;
            private bool inBody;
            private Event result;
            internal readonly int Options;
            internal readonly bool Media;
            internal int Width, Height, Period, Frames, Index;
            internal int FrameBytes { get { return Width*Height*2; } }
            internal byte[] Data;
            internal int Size { get { return length; } }
            internal VideoPcm Audio;

            internal Avi(int options, bool media)
            {
                Options=options;
                Media=media;
            }

            private int NextByte(Ft812 ft)
            {
                if (left==0)
                {
                    if (Media)
                    {
                        int r=Get(ft.mediaPointers,0), w=Get(ft.mediaPointers,4);
                        Check(Inside(r,4,ft.mediaSize) && Inside(w,4,ft.mediaSize) && ((r|w)&3)==0);
                        if (r==w) return -1;
                        stash=Get(ft.ram,ft.mediaBase+r);
                        Put(ft.mediaPointers,0,r+4==ft.mediaSize ? 0 : r+4);
                    }
                    else
                    {
                        // One word held for the command, even when waiting for input.
                        if (((ft.wr-ft.rd)&4095)<8) return -1;
                        ft.rd=(ft.rd+4)&4095;
                        stash=Get(ft.fifo,ft.rd);
                    }
                    left=4;
                }
                int value=stash&255;
                stash=(int)((uint)stash>>8);
                --left;
                ++offset;
                return value;
            }

            private static void Check(bool ok)
            {
                if (!ok) throw new InvalidDataException("FT812 AVI");
            }

            private void Enter(int type,int end)
            {
                Check(depth<ends.Length && (end&1)==0 && end>=offset);
                types[depth]=type;
                ends[depth++]=end;
                collected=0;
                needed=8;
            }

            private void Chunk()
            {
                int parent=types[depth-1];
                int id=(kind&255)-48, digit=((kind>>8)&255)-48;
                int stream=(uint)id<10 && (uint)digit<10 ? id*10+digit : -1;
                int suffix=(int)((uint)kind>>16);
                result=Event.NeedInput;
                if (parent==Movi || parent==Rec)
                {
                    if (stream>=0 && stream==(pictureStream<0 ? 0 : pictureStream) &&
                        (suffix==0x6364 || suffix==0x6264))
                    {
                        Check(length<=4*1024*1024 && Index<Frames && (length!=0 || Index!=0));
                        result=Event.Frame;
                    }
                    if (Audio!=null && stream==audioStream && suffix==0x6277 && length!=0)
                    {
                        Check(length<=256*1024);
                        result=Event.Audio;
                    }
                }
                if ((result==Event.Frame || result==Event.Audio) && (Data==null || Data.Length<length))
                    Data=new byte[Math.Min(4*1024*1024,(length+16383)&~16383)];
                inBody=true;
                body=0;
                pad=length&1;
            }

            private Event Complete()
            {
                int parent=types[depth-1];
                if (kind==Avih && parent==Hdrl)
                {
                    Check(length>=40 && Width==0);
                    Period=Get(header,0);
                    Frames=Get(header,16);
                    Width=Get(header,32);
                    Height=Get(header,36);
                    Check(Period>0 && Frames>0 && Width>0 && Width<=2047 && Height>0 && Height<=2047);
                    Check(FrameBytes<=1<<20);
                    return Event.Header;
                }
                if (kind==Strh && parent==Strl)
                {
                    Check(length>=8);
                    if (Get(header,0)==Vids && pictureStream<0) pictureStream=currentStream;
                    if (Get(header,0)==Auds && audioStream<0) audioStream=currentStream;
                }
                if (kind==Strf && parent==Strl && audioStream==currentStream &&
                    audioStream>=0 && (Options&WithSound)!=0 && length>=16)
                    Audio=VideoPcm.Create(header,FrameBytes);
                if (result==Event.Frame) ++Index;
                return result;
            }

            internal Event Read(Ft812 ft)
            {
                for (;;)
                {
                    if (!inBody && collected==0 && offset!=0)
                    {
                        while (depth>0 && offset==ends[depth-1]) --depth;
                        if (depth==0)
                        {
                            Check(Frames!=0 && Index==Frames);
                            return Event.End;
                        }
                        Check(ends[depth-1]-offset>=8);
                    }
                    if (!inBody)
                    {
                        while (collected<needed)
                        {
                            int b=NextByte(ft);
                            if (b<0) return Event.NeedInput;
                            header[collected++]=(byte)b;
                        }
                        kind=Get(header,0);
                        length=Get(header,4);
                        if (depth==0)
                        {
                            Check(kind==Riff && length>=4 && length<=int.MaxValue-8 && Get(header,8)==AviType);
                            Enter(AviType,8+length);
                            continue;
                        }
                        if (needed==8)
                        {
                            Check(length>=0 && length<=ends[depth-1]-offset);
                            if (kind==List)
                            {
                                Check(length>=4);
                                needed=12;
                                continue;
                            }
                        }
                        if (kind==List)
                        {
                            int type=Get(header,8);
                            Check(type!=Movi || Width!=0);
                            if (type==Strl) ++currentStream;
                            if (type==Hdrl || type==Strl || type==Movi || type==Rec)
                            {
                                Enter(type,offset+(length-4));
                                continue;
                            }
                            length-=4;
                        }
                        Chunk();
                    }
                    while (body<length)
                    {
                        int b=NextByte(ft);
                        if (b<0) return Event.NeedInput;
                        if (result==Event.Frame || result==Event.Audio) Data[body]=(byte)b;
                        else if (body<header.Length) header[body]=(byte)b;
                        ++body;
                    }
                    if (pad!=0 && NextByte(ft)<0) return Event.NeedInput;
                    inBody=false;
                    needed=8;
                    collected=0;
                    Event outcome=Complete();
                    if (outcome!=Event.NeedInput) return outcome;
                }
            }
        }
    }
}
