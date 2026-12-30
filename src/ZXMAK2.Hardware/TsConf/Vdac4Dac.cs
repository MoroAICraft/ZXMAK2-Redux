namespace ZXMAK2.Hardware.TsConf
{
    // Digital path of AudioPlayer (0.1.203) and the PCM5102 input.
    // The pair is aligned to the MSB after the Philips one-bit WS delay.
    // No simulation of the analog filter, PLL lock or physical line noise.
    internal sealed class Vdac4Dac
    {
        private uint noise=0x9E3779B9u;
        private long current=-1;
        private uint a,b,rawA,rawB;
        private bool haveNext;
        private int lastVolume;
        internal int WordClock { get; private set; }
        internal int BitClock { get { return WordClock*64; } }
        internal ulong Slots { get; private set; }

        internal void Clear()
        {
            current=-1;
            haveNext=false;
            Slots=0;
        }

        // Firmware ditherScale. No dither on digital silence, mute or unity.
        private int Scale(int sample,int volume)
        {
            if (volume==255) return sample;
            int value=sample*volume;
            if (value==0) return 0;
            noise^=noise<<13;
            noise^=noise>>17;
            noise^=noise<<5;
            int d=(int)(noise&255)+(int)((noise>>8)&255)-255;
            return (value+d+128)>>8;
        }

        private uint Pair(uint data,int volume)
        {
            return (uint)(ushort)Scale((short)data,volume) |
                   (uint)(ushort)Scale((short)(data>>16),volume)<<16;
        }

        private uint Output(uint data)
        {
            Slots=((ulong)(ushort)data<<48) | (data&0xffff0000u);
            return (uint)(Slots>>48) | ((uint)Slots&0xffff0000u);
        }

        internal uint Tone(uint data,int volume,int rate)
        {
            WordClock=rate;
            return Output(Pair(data,volume));
        }

        // Index counts original stereo pairs. Cache the two adjacent DAC
        // samples across calls so interpolation never re-rolls their dither.
        internal uint Convert(uint leftRight,uint following,long index,int fraction,
            int rate,int hostRate,int volume)
        {
            long tick=index;
            WordClock=rate;
            if (rate<16000)
            {
                WordClock=rate*2;
                tick*=2;
                fraction*=2;
                if (fraction<hostRate) following=leftRight;
                else { fraction-=hostRate; tick++; }
            }
            if (current!=tick || volume!=lastVolume || leftRight!=rawA)
            {
                a=haveNext && current+1==tick && volume==lastVolume && rawB==leftRight ?
                    b : Pair(leftRight,volume);
                current=tick;
                rawA=leftRight;
                haveNext=false;
                lastVolume=volume;
            }
            uint encoded=Output(a);
            if (fraction==0) return encoded;
            if (!haveNext || rawB!=following)
            {
                rawB=following;
                b=Pair(following,volume);
                haveNext=true;
            }
            int l=(short)encoded,r=(short)(encoded>>16);
            l+=(int)((long)((short)b-l)*fraction/hostRate);
            r+=(int)((long)((short)(b>>16)-r)*fraction/hostRate);
            return (uint)(ushort)l | (uint)(ushort)r<<16;
        }
    }
}
