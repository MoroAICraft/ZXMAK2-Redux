using System;
using System.IO;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Ft812
    {
        private bool VideoAudible { get { return videoSound!=null && videoSound.Playing; } }

        private void StartVideoSound()
        {
            if (videoSound==null || videoSound.Playing || videoSound.Count==0) return;
            AlignAudio();
            videoSound.Playing=true;
            ScheduleAudio();
        }

        // OPT_SOUND reserves 32 KiB immediately after the RGB565 picture.
        // Keep only decoded high bytes there. One encoded chunk may be
        // pending when this ring fills. Never overwrite an unread sample.
        private sealed class VideoPcm
        {
            private int start, rate, format, align, channels, bits;
            private int read, fraction, level, index, pos, end;
            private byte[] input;
            private bool high;
            internal bool Playing;
            internal int Count { get; private set; }
            internal bool HasInput { get { return pos<end; } }

            internal static VideoPcm Create(byte[] data,int address)
            {
                var sound=new VideoPcm {
                    format=Get(data,0)&65535, channels=Get(data,0)>>16,
                    rate=Get(data,4), align=Get(data,12)&65535,
                    bits=Get(data,12)>>16, start=address
                };
                if (address<=0 || sound.rate<1 || sound.rate>65535 ||
                    (sound.channels!=1 && sound.channels!=2)) return null;
                if (sound.format==17)
                    return sound.bits==4 && sound.channels==1 && sound.align>=4 ? sound : null;
                if (sound.format==1 && (sound.bits==8 || sound.bits==16) ||
                    sound.format==7 && sound.bits==8)
                    return sound.align==sound.channels*(sound.bits/8) ? sound : null;
                return null;
            }

            internal void Begin(byte[] data,int count)
            {
                if (count%align!=0) throw new InvalidDataException();
                input=data;
                pos=0;
                end=count;
                high=false;
            }

            private int Channel()
            {
                if (bits==16) ++pos;
                int value=input[pos++];
                return format==7 ? MuLaw(value)>>8 : unchecked((sbyte)value);
            }

            private int Decode()
            {
                if (format!=17)
                {
                    int value=Channel();
                    return channels==1 ? value : (value+Channel())/2;
                }
                // WAVE_FORMAT_IMA_ADPCM starts each block with its own
                // predictor, unlike headerless REG_PLAYBACK_FORMAT=2.
                if (pos%align==0)
                {
                    level=unchecked((short)Get(input,pos));
                    index=input[pos+2];
                    if (index>88) throw new InvalidDataException();
                    pos+=4;
                    return level>>8;
                }
                int code=(input[pos]>>(high ? 4 : 0))&15;
                if (high) ++pos;
                high=!high;
                return Ima(code,ref level,ref index)>>8;
            }

            internal bool Feed(byte[] ram)
            {
                while (pos<end && Count<32768)
                {
                    ram[start+((read+Count)&32767)]=unchecked((byte)Decode());
                    ++Count;
                }
                return pos==end;
            }

            internal int Sample(byte[] ram,int outputRate)
            {
                int value=unchecked((sbyte)ram[start+read])<<8;
                fraction+=rate;
                while (fraction>=outputRate)
                {
                    fraction-=outputRate;
                    read=(read+1)&32767;
                    if (--Count==0) { Playing=false; break; }
                }
                return value;
            }
        }
    }
}
