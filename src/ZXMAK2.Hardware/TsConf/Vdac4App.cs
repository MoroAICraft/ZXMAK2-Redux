using System;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Esp
    {
        private bool videoApp;
        private bool PlayerApp { get { return active != null && active.Name == "PLAYER.ELF"; } }
        private Vdac4Modules.Entry active;
        private string uploadName;
        private byte[] upload;
        private int uploaded;
        private uint stamp;

        private void CancelTransfer()
        {
            upload = null;
            uploadName = null;
            uploaded = 0;
        }

        internal void ResetClient()
        {
            if (CardHeld)
            {
                ReleaseCard();
                input.Clear();
                output.Clear();
                size = remaining = previousLength = 0;
                shared[60] = 0x5a;
                posted = outstanding = echoGood = readComplete = false;
            }
            probeAction = 0;
            mediaLength = 0;
            putArmed = putGood = writeComplete = false;
            coreApp = false;
            ResetNetwork();
            active = null;
            videoApp = false;
            CancelTransfer();
        }

        private bool NameIs(int start, string name)
        {
            if (size - 1 != start + name.Length + 1 || frame[size-2] != 0) return false;
            for (int i=0; i<name.Length; i++)
                if (frame[start+i] != name[i]) return false;
            return true;
        }

        private void Ack(byte command, bool ok)
        {
            response[0] = (byte)(ok ? 1 : 0);
            SendFrame((byte)(command | 128),1);
        }

        private string ModuleName(int start)
        {
            // WC sends a fixed-width field. Bytes following the first NUL
            // belong to the plugin's scratch area, not to the module name.
            int length = 0;
            while (start+length < size-1 && length < 13 && frame[start+length] != 0) length++;
            if (length < 5 || length > 12) return null;
            for (int i=0; i<length; i++)
            {
                byte c = frame[start+i];
                if (i == length-4 && c == '.') continue;
                if ((c<'0' || c>'9') && (c<'A' || c>'Z') && (c<'a' || c>'z') &&
                    c != '-' && c != '_' && c != '~') return null;
            }
            string name = System.Text.Encoding.ASCII.GetString(frame,start,length).ToUpperInvariant();
            return name.EndsWith(".ELF",StringComparison.Ordinal) || Vdac4Modules.IsResource(name) ? name : null;
        }

        internal void ForgetLx()
        {
            // A staged application DMA belongs only to its original session.
            if (mediaLength != 0 && mediaCommand == 0x71)
            {
                mediaLength = 0;
                putArmed = putGood = writeComplete = false;
            }
            if (active != null && active.Image != null) active = null;
        }

        private void StopApp(long clock)
        {
            coreApp = false;
            owner.StopDemo();
            owner.StopLx();
            if (videoApp) owner.StopMovie(clock);
            if (PlayerApp) { direct = null; owner.Player.Stop(); }
            active = null;
            videoApp = false;
        }

        private string StartApp(string name, long clock, out byte status)
        {
            status = 255;
            if (name == null) return null;
            var entry = owner.Modules.Find(name);
            // Repeated APP_START of an unchanged entry returns the current descriptor.
            if (entry != null && entry == active && entry.Image != null && owner.LxActive)
            {
                status = 0;
                return owner.LxIdentity;
            }
            if (entry == null || active != entry || !(videoApp || PlayerApp || owner.DemoActive))
                StopApp(clock);
            if (entry == null) { status = 253; return null; } // ZM_NOT_FOUND
            string id;
            switch (name)
            {
                case "DOOM.ELF":
                case "ROOMTEST.ELF":
                case "BOING.ELF":
                    if (entry.Image == null || (name == "ROOMTEST.ELF" && !Ft812.Has3D)) return null;
                    id = owner.StartLx(entry, clock);
                    if (id == null) return null;
                    break;
                case "DEMO3D.ELF":
                    if (!owner.DemoActive && !owner.StartDemo(clock)) return null;
                    id = "demo3d\0" + "1.2\0";
                    break;
                case "PLAYER.ELF":
                    id = "player\0" + "1.53\0";
                    break;
                case "VIDEO.ELF":
                    videoApp = true;
                    id = "video\0" + "0.13\0";
                    break;
                default: return null; // No compatible guest application model
            }
            active = entry;
            status = 0;
            return id;
        }

        private void ModulePut(byte[] bytes, int start, int count, uint offset)
        {
            bool accept = upload != null && count > 0 && offset == uploaded &&
                count <= upload.Length-uploaded;
            if (accept)
            {
                Buffer.BlockCopy(bytes,start,upload,uploaded,count);
                uploaded += count;
            }
            response[0] = (byte)(accept ? 1 : 0);
            Put32(response,1,(uint)uploaded);
            SendFrame(0xea,5);
        }

        private void ModuleCommand(byte command, long clock)
        {
            int n = size - 5;
            switch (command)
            {
                case 0x69:
                    CancelTransfer();
                    response[0] = 3;
                    string name = n >= 10 ? ModuleName(13) : null;
                    if (frame[4] != (Vdac4Modules.IsResource(name) ? 1 : 0)) name = null;
                    if (name != null && Get32(5) != 0)
                    {
                        uint length = Get32(5);
                        stamp = Get32(9);
                        var entry = owner.Modules.Find(name);
                        if (entry != null && entry.Size == length && entry.Stamp == stamp)
                            response[0] = 0;
                        else if (!owner.Modules.CanFit(name,length,active)) response[0] = 2;
                        else
                        {
                            uploadName = name;
                            upload = new byte[length];
                            response[0] = 1;
                        }
                    }
                    Put32(response,1,(uint)owner.Modules.Free);
                    SendFrame(0xe9,5);
                    return;
                case 0x6a:
                    ModulePut(frame,8,n-4,n >= 4 ? Get32(4) : uint.MaxValue);
                    return;
                case 0x6b:
                    bool ok = n == 0 && upload != null && uploaded == upload.Length &&
                        owner.Modules.Store(uploadName,stamp,upload,active);
                    CancelTransfer();
                    Ack(command,ok);
                    return;
                case 0x6c:
                    byte status;
                    string id = StartApp(ModuleName(4),clock,out status);
                    response[0] = status;
                    response[1] = response[2] = 0;
                    SendFrame(0xec,id == null ? 3 : 1+Text(id,1));
                    if (id != null && DoomApp) owner.FlushLxFrames();
                    return;
                case 0x6d:
                    StopApp(clock);
                    Ack(command,true);
                    return;
            }
        }

        private void VideoCommand(byte command, long clock)
        {
            int n = size - 5;
            Vdac4Movie movie = owner.Movie;
            bool ok = false;
            if (movie != null) movie.KeepAlive(clock);
            switch (command)
            {
                case 0x70:
                    ok = NameIs(4,"VIDEO") && owner.StartMovie(clock);
                    break;
                case 0x72:
                    if (movie != null && n >= 18 && frame[4] == 1)
                        movie.Status(frame[5],Get32(6),Get32(10),Get32(14),Get32(18),clock);
                    response[0] = (byte)owner.MovieState;
                    Put32(response,1,movie == null ? 0 : owner.LinkVersion);
                    Put32(response,5,movie == null ? 0 : movie.Slots);
                    Put32(response,9,movie == null ? 0 : movie.Aborts);
                    response[11] = movie == null ? (byte)0 : movie.AudioState;
                    response[12] = movie == null ? (byte)0 : movie.FeedState;
                    response[13] = 0;
                    SendFrame(0xf2,14);
                    return;
                case 0x73:
                    owner.StopMovie(clock);
                    ok = true;
                    break;
                case 0x76:
                    ok = movie != null && n >= 5 && movie.Header(Get32(4),frame[8] != 0,frame,9,n-5);
                    break;
                case 0x77: case 0x78: case 0x79:
                    ok = movie != null && movie.Overlay(command,frame,4,n,clock);
                    break;
                case 0x7a:
                    ok = StartFeed(movie,n);
                    break;
                case 0x7b: StopFeed(); ok = true; break;
            }
            Ack(command,ok);
        }
    }
}
