using System;

namespace ZXMAK2.Hardware.TsConf
{
    // VDAC2 Rev A/B: FT812 pin 3, filter R10..12, coupling C16, VGA_PIN 10.
    // The Tang implementation uses a different transport and never enters here.
    internal sealed partial class Ft812
    {
        private int audioRate = 44100, frameSamples = 882, audioPos;
        private long audioOrigin, nextAudio = long.MaxValue;
        private uint[] pcm, spare;
        internal uint[] CompletedAudio { get; private set; }

        private int effect, pipTime, pipEnd;
        private double wave, step, wave2, step2;
        private bool muted;
        private int startSample, lengthBytes, encoding, sampleIndex, fraction;
        private int predictor, stepIndex, decoded;
        private bool programmedLoop;

        internal void ConfigureAudio(int rate)
        {
            if (tang) return;
            frameSamples = (Math.Max(1,rate)+25)/50;
            if (frameSamples == 0) frameSamples = 882;
            audioRate = frameSamples*50;
            pcm = spare = null;
            ResetAudio();
        }

        private void ResetAudio()
        {
            reg[0x80] = reg[0x84] = 255;
            Put(reg,0xc0,8000);
            reg[0xcc] = reg[0x8c] = 0;
            muted = false;
            effect = lengthBytes = audioPos = 0;
            audioOrigin = at-at%TsRenderer.FrameClocks;
            nextAudio = long.MaxValue;
            pcm = CompletedAudio = null;
        }

        private void ScheduleAudio()
        {
            nextAudio = (effect == 0 && lengthBytes == 0 && !VideoAudible) || audioPos >= frameSamples
                ? long.MaxValue
                : audioOrigin+((long)(audioPos+1)*TsRenderer.FrameClocks+frameSamples-1)/frameSamples;
        }

        private void AlignAudio()
        {
            if (effect == 0 && lengthBytes == 0 && !VideoAudible)
            {
                // Inactive chips have no sample tick and no allocated transport.
                long dt = at-audioOrigin;
                if (dt < 0 || dt > TsRenderer.FrameClocks)
                {
                    audioOrigin = at-at%TsRenderer.FrameClocks;
                    dt = at-audioOrigin;
                }
                audioPos = (int)(dt*frameSamples/TsRenderer.FrameClocks);
            }
        }

        private void TriggerAudio(int regOffset)
        {
            AlignAudio();
            if (regOffset == 0x8c) StartEffect();
            else
            {
                // BRT_AN_088 2.9.2: either value triggers playback. A zero
                // length followed by a write to PLAY stops it.
                startSample = Get(reg,0xb4) & 0xffff8;
                int count = Get(reg,0xb8) & 0xffff8;
                encoding = reg[0xc4] & 3;
                programmedLoop = (reg[0xc8] & 1) != 0;
                lengthBytes = encoding != 3 && Inside(startSample,count,ram.Length) ? count : 0;
                sampleIndex = fraction = predictor = stepIndex = 0;
                Put(reg,0xbc,startSample);
                reg[0xcc] = (byte)(lengthBytes == 0 ? 0 : 1);
                if (lengthBytes != 0) DecodeSample();
            }
            ScheduleAudio();
        }

        private void StartEffect()
        {
            int id = reg[0x88], note = reg[0x89];
            if (note == 0) note = 60;
            wave = wave2 = step2 = 0;
            step = 440.0*Math.Pow(2.0,(Math.Min(note,127)-69)/12.0)/audioRate;
            pipTime = pipEnd = 0;
            if (id >= 1 && id <= 4) effect = id;
            else if (id >= 0x10 && id <= 0x1f)
            {
                effect = 1;
                // Approximate short pips. Do not substitute a pitched wave
                // for a sample instrument from the FT812 ROM.
                pipEnd = ((id-0x10)*2+1)*(audioRate/10);
            }
            else
            {
                int key = "123456789*0#".IndexOf(id == 0x2c ? '*' : (char)id);
                if (key >= 0)
                {
                    effect = 5;
                    step = (key < 3 ? 697 : key < 6 ? 770 : key < 9 ? 852 : 941)/(double)audioRate;
                    step2 = (key%3 == 0 ? 1209 : key%3 == 1 ? 1336 : 1477)/(double)audioRate;
                }
                else
                {
                    if (id == 0x60 || id == 0x61) muted = id == 0x60;
                    effect = 0;
                    if (id != 0 || reg[0x8c] != 0) Irq(8);
                }
            }
            reg[0x8c] = (byte)(effect == 0 ? 0 : 1);
        }

        private int SynthSample()
        {
            double value;
            switch (effect)
            {
                case 1: value = wave < .5 ? 1 : -1; break;
                case 2: value = Math.Sin(2*Math.PI*wave); break;
                case 3: value = wave*2-1; break;
                case 4: value = 1-4*Math.Abs(wave-.5); break;
                default:
                    value = .5*(Math.Sin(2*Math.PI*wave)+Math.Sin(2*Math.PI*wave2));
                    wave2 += step2;
                    if (wave2 >= 1) wave2 -= Math.Floor(wave2);
                    break;
            }
            wave += step;
            if (wave >= 1) wave -= Math.Floor(wave);
            if (pipEnd != 0)
            {
                if ((pipTime/(audioRate/10) & 1) != 0) value = 0;
                if (++pipTime == pipEnd)
                {
                    effect = reg[0x8c] = 0;
                    Irq(8);
                }
            }
            return (int)(32767*value);
        }

        // IMA mono predictor. The low nibble precedes the high nibble.
        private static readonly int[] IndexChange = {-1,-1,-1,-1,2,4,6,8};
        private static readonly int[] ImaSteps = {
            7,8,9,10,11,12,13,14,16,17,19,21,23,25,28,31,34,37,41,45,50,55,60,66,73,
            80,88,97,107,118,130,143,157,173,190,209,230,253,279,307,337,371,408,449,
            494,544,598,658,724,796,876,963,1060,1166,1282,1411,1552,1707,1878,2066,
            2272,2499,2749,3024,3327,3660,4026,4428,4871,5358,5894,6484,7132,7845,
            8630,9493,10442,11487,12635,13899,15289,16818,18500,20350,22385,24623,27086,29794,32767
        };

        private static int MuLaw(int raw)
        {
            int u = raw ^ 255;
            int amplitude = (((u & 15)*8+132) << ((u >> 4) & 7))-132;
            return (u & 128) != 0 ? -amplitude : amplitude;
        }

        private static int Ima(int code, ref int level, ref int index)
        {
            int scale = ImaSteps[index], delta = scale >> 3;
            if ((code & 1) != 0) delta += scale >> 2;
            if ((code & 2) != 0) delta += scale >> 1;
            if ((code & 4) != 0) delta += scale;
            level += (code & 8) == 0 ? delta : -delta;
            level = Math.Max(-32768,Math.Min(32767,level));
            index = Math.Max(0,Math.Min(88,index+IndexChange[code & 7]));
            return level;
        }

        private void DecodeSample()
        {
            int ptr = startSample+(encoding == 2 ? sampleIndex >> 1 : sampleIndex);
            Put(reg,0xbc,ptr);
            int raw = ram[ptr];
            if (encoding == 0) decoded = unchecked((sbyte)raw) << 8;
            else if (encoding == 1) decoded = MuLaw(raw);
            else decoded = Ima((raw >> (4*(sampleIndex & 1))) & 15,ref predictor,ref stepIndex);
        }

        private int PlaybackSample()
        {
            if ((reg[0x5ec] & 1) != 0) return 0;
            int value = decoded;
            fraction += R(0xc0) & 65535;
            while (fraction >= audioRate)
            {
                fraction -= audioRate;
                if (++sampleIndex >= (encoding == 2 ? lengthBytes*2 : lengthBytes))
                {
                    if (!programmedLoop)
                    {
                        Put(reg,0xbc,(startSample+lengthBytes)&0xfffff);
                        lengthBytes = reg[0xcc] = 0;
                        Irq(16);
                        break;
                    }
                    sampleIndex = predictor = stepIndex = 0;
                }
                DecodeSample();
            }
            return value;
        }

        private void AdvanceAudio(long time)
        {
            int end = time >= audioOrigin+TsRenderer.FrameClocks ? frameSamples :
                (int)((time-audioOrigin)*frameSamples/TsRenderer.FrameClocks);
            while (audioPos < end && (effect != 0 || lengthBytes != 0 || VideoAudible))
            {
                if (sleeping) { audioPos = end; break; }
                int sample = effect != 0 ? SynthSample()*reg[0x84] : 0;
                if (lengthBytes != 0) sample += PlaybackSample()*reg[0x80];
                if (VideoAudible) sample += videoSound.Sample(ram,audioRate)*reg[0x80];
                // Conservative headroom for the mono source mixed alongside AY.
                int mono = muted ? 0 : sample/(255*4);
                if (mono != 0)
                {
                    if (pcm == null)
                    {
                        pcm = spare ?? new uint[frameSamples];
                        spare = null;
                        Array.Clear(pcm,0,pcm.Length);
                    }
                    uint channel = unchecked((ushort)mono);
                    pcm[audioPos] = channel | channel << 16;
                }
                ++audioPos;
            }
            ScheduleAudio();
        }

        internal void FinishAudio(long time)
        {
            if (nextAudio != long.MaxValue) AdvanceAudio(audioOrigin+TsRenderer.FrameClocks);
            if (CompletedAudio != null) spare = CompletedAudio;
            CompletedAudio = pcm;
            pcm = null;
            audioPos = 0;
            audioOrigin = time-time%TsRenderer.FrameClocks;
            ScheduleAudio();
        }
    }
}
