using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Esp
    {
        private void PlayerWord(int i, int value)
        {
            response[i] = (byte)value;
            response[i+1] = (byte)(value>>8);
        }

        // PLAYER 1.53 wire records. Keep Tang GUI flags clear so that
        // VDAC4MP3.WMF draws its own Z80 text window. No cover or FFT data.
        private void PlayerCommand(byte command, long clock)
        {
            var player = owner.Player;
            int n = size-5;
            byte reply = (byte)(command|128);
            Array.Clear(response,0,33);
            switch (command)
            {
                case 0x2f: // AUDIO_VIEW
                    PlayerWord(2,player.Duration);
                    PlayerWord(4,player.Seconds);
                    SendFrame(reply,player.RadioView(response));
                    break;
                case 0x30: // AUDIO_OPEN
                    direct = null;
                    player.Stop();
                    if (n == 1 && frame[4] == 32)
                    {
                        owner.Modules.ReleaseResource();
                        response[0] = 1;
                    }
                    else if (player.OpenSource(owner.Modules,frame,n,Get32(5)))
                    {
                        owner.StopTone();
                        response[0] = (byte)(OpenDirect(n) ? 129 : 1);
                    }
                    Put32(response,1,(uint)player.Free);
                    SendFrame(reply,6);
                    break;
                case 0x31: // AUDIO_DATA
                    response[0] = direct == null ? player.Write(frame,4,n) : (byte)2;
                    Put32(response,1,(uint)player.Free);
                    SendFrame(reply,5);
                    break;
                case 0x32: // AUDIO_CLOSE
                    if (n != 0 && frame[4] != 0)
                    {
                        if (direct == null) player.Drain();
                    }
                    else { direct = null; player.Stop(); owner.StopTone(); }
                    Ack(command,true);
                    break;
                case 0x33: // AUDIO_STATUS
                    response[0] = (byte)player.State;
                    response[1] = (byte)((player.Finished ? 1 : 0) | (player.Decoded ? 2 : 0) |
                        (player.Buffering ? 4 : 0) | (player.Paused ? 8 : 0) | player.SourceFlags);
                    Put32(response,2,(uint)player.Free);
                    Put32(response,6,(uint)player.Queued);
                    if (player.Decoded)
                    {
                        PlayerWord(10,player.Rate);
                        response[12] = (byte)player.Channels;
                        PlayerWord(13,player.Bitrate);
                        response[24] = (byte)player.Format;
                        response[25] = (byte)player.Info(7);
                        PlayerWord(26,player.Info(5));
                        PlayerWord(28,player.Info(6));
                        response[30] = (byte)player.Info(8);
                    }
                    if (player.IsRadio)
                    {
                        PlayerWord(26,player.Info(5));
                        PlayerWord(28,player.Info(6));
                    }
                    PlayerWord(15,player.Seconds);
                    PlayerWord(19,player.Errors);
                    PlayerWord(21,player.Underruns);
                    response[23] = (byte)owner.DacVolume;
                    SendFrame(reply,33);
                    if (n >= 13 && frame[4] == 1 && (frame[5]&2) != 0) StopApp(clock);
                    break;
                case 0x36:
                    player.Pause(n > 0 && frame[4] != 0);
                    Ack(command,true);
                    break;
                case 0x38:
                    if (n > 0 && player.Step((sbyte)frame[4]))
                    {
                        response[0] = 1;
                        PlayerWord(1,player.Info(5));
                    }
                    SendFrame(reply,3);
                    break;
                case 0x39: // AUDIO_FLUSH
                    if (n >= 4 && player.Seek(Get32(4),n >= 8 ? (long)Get32(8) : -1))
                        response[0] = 1;
                    Put32(response,1,(uint)player.Free);
                    SendFrame(reply,5);
                    break;
                case 0x3a:
                    if (player.State != 0) response[0] = 1;
                    SendFrame(reply,5);
                    break;
                case 0x3b: case 0x3d:
                    response[0] = 2;
                    Put32(response,5,(uint)player.Free);
                    SendFrame(reply,9);
                    break;
                case 0x3c:
                    response[0] = 2;
                    if (n != 0) response[1] = frame[4];
                    SendFrame(reply,2);
                    break;
                case 0x3f:
                    SendFrame(reply,player.RadioTags(response));
                    break;
            }
        }
    }
}
