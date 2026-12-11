using System;
using System.IO;
using System.Xml;
using System.Drawing;
using ZXMAK2;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.General;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;

// Real ERS menu T key, generated BASIC tape, no replacement of the loader.
static class TapeMenuProbe
{
    sealed class Keys : IKeyboardState { public Key? Held; public bool this[Key k] { get { return Held == k; } } }
    static Spectrum machine;
    static readonly Keys keys = new Keys();
    static ITapeDevice tape;
    static IMemoryDevice memory;
    static int edges, reads, romReads, dosReads, frames, traps;
    static string output;
    static readonly byte[] marker = {0,10,9,0,0xEA,(byte)'V',(byte)'1',(byte)'0',(byte)'7',(byte)'T',(byte)'A',(byte)'P',13};
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static void Frames(int count)
    {
        for (int i = 0; i < count; i++) {
            machine.BusManager.FindDevice<KeyboardDevice>().KeyboardState = keys;
            machine.BusManager.FindDevice<CmosPentEvo>().KeyboardState = keys;
            machine.ExecuteFrame(); frames++;
        }
    }
    static void Press(Key key) { keys.Held = key; Frames(8); keys.Held = null; Frames(8); }
    static bool Loaded()
    {
        // Find BASIC bytes in CPU-visible BASIC RAM, not in unpaged ROM/tape data.
        for (int p = 0x5C00; p < 0x8000-marker.Length; p++) {
            int n=0; while(n < marker.Length && memory.RDMEM_DBG((ushort)(p+n)) == marker[n]) n++;
            if(n == marker.Length) return true;
        }
        return false;
    }
    static void Shot(string name)
    {
        var ula=machine.BusManager.FindDevice<UlaPentEvo>(); ula.ForceRedrawFrame(); var v=ula.VideoData;
        using(var b=new Bitmap(v.Size.Width,v.Size.Height)) {
            for(int y=0;y<b.Height;y++) for(int x=0;x<b.Width;x++) b.SetPixel(x,y,Color.FromArgb(v.Buffer[y*b.Width+x]));
            b.Save(Path.Combine(output,name+".png"));
        }
        Console.WriteLine("STATE {0} frame={1} PC={2:X4} tape={3} playing={4} block={5} pulse={6} loaded={7} reads={8} dosReads={9} romReads={10} trapVisits={11} starts={12}",
            name,frames,machine.CPU.regs.PC,tape.HasTape,tape.IsPlay,tape.CurrentBlock,tape.Position,Loaded(),reads,dosReads,romReads,traps,edges);
    }
    static void Block(Stream s, byte[] bytes) { s.WriteByte((byte)bytes.Length); s.WriteByte((byte)(bytes.Length>>8)); s.Write(bytes,0,bytes.Length); }
    static byte[] Image()
    {
        var header=new byte[19]; System.Text.Encoding.ASCII.GetBytes("V107TAPE  ").CopyTo(header,2);
        header[12]=(byte)marker.Length; header[15]=0x80; header[16]=(byte)marker.Length;
        for(int i=0;i<18;i++) header[18]^=header[i];
        var data=new byte[marker.Length+2]; data[0]=255; marker.CopyTo(data,1);
        for(int i=0;i<data.Length-1;i++) data[data.Length-1]^=data[i];
        using(var s=new MemoryStream()) { Block(s,header); Block(s,data); return s.ToArray(); }
    }
    [STAThread] static int Main(string[] args)
    {
        try {
            PortableBootstrap.Initialize();
            bool quick=args[0]=="1", auto=args[1]=="1", toggleL=args[2]=="1", empty=args.Length>4 && args[4]=="empty";
            output=Path.GetFullPath(args[3]); Directory.CreateDirectory(output);
            var config=new XmlDocument(); config.Load(PortablePaths.ConfigFile("machines.config"));
            var bus=config.SelectSingleNode("/Machines/Bus[@name='ZX-Evo BSconf']");
            Check(bus.SelectNodes(".//@sdPath|.//@sdImage|.//@hostFolder|.//@ideImage|.//@fileName|.//@neoGsSdImage").Count==0,"External media in test profile");
            machine=new Spectrum(); machine.BusManager.Init(machine,true); machine.BusManager.LoadConfigXmlChecked(bus);
            memory=machine.BusManager.FindDevice<IMemoryDevice>(); tape=machine.BusManager.FindDevice<ITapeDevice>();
            foreach(var page in memory.RamPages) Array.Clear(page,0,page.Length);
            machine.DebugReset(); Frames(200); tape.UseTraps=quick; tape.UseAutoPlay=auto;
            if(toggleL) Press(Key.L);
            byte[] data=Image(); File.WriteAllBytes(Path.Combine(output,"generated-menu.tap"),data);
            if(!empty) using(var stream=new MemoryStream(data)) machine.BusManager.LoadManager.GetSerializer(".tap").Deserialize(stream);
            tape.TapeStateChanged+=delegate { if(tape.IsPlay) edges++; };
            var rd=machine.CPU.RDPORT;
            machine.CPU.RDPORT=delegate(ushort port) {
                if((port&1)==0) {
                    reads++; if(memory.DOSEN) dosReads++; if(memory.IsRom48) romReads++;
                    if(reads<=12) Console.WriteLine("READ port={0:X4} PC={1:X4} DOSEN={2} ROM48={3}",port,machine.CPU.regs.PC,memory.DOSEN,memory.IsRom48);
                }
                return rd(port);
            };
            ((IBusManager)machine.BusManager).Events.SubscribePreCycle(delegate {
                if(machine.CPU.regs.PC==0x056B || machine.CPU.regs.PC==0x059E) traps++;
            });
            Shot("before-T"); Press(Key.T); Frames(100); Shot("after-T");
            if(!auto) { Check(!tape.IsPlay && !Loaded(),"Auto Play OFF must wait for manual Play"); if(!empty) tape.Play(); }
            int remaining=1000; while(!Loaded() && remaining-- > 0) Frames(1);
            Shot("final");
            Console.WriteLine("RESULT quick={0} auto={1} L={2} empty={3} loaded={4}",quick,auto,toggleL,empty,Loaded());
            bool separateSdLoader=toggleL;
            Check(empty || separateSdLoader ? !Loaded() && !tape.IsPlay : Loaded(), "Expected real ERS T result for selected tape source");
            if(!empty && !separateSdLoader) {
                tape.Stop(); Check(!tape.IsPlay,"Explicit stop");
                tape.Rewind(); Check(!tape.IsPlay && tape.CurrentBlock==0,"Rewind preserves inserted tape");
                foreach(var page in memory.RamPages) Array.Clear(page,0,page.Length);
                machine.DebugReset(); Frames(200); Check(!Loaded(),"Replay must start from cleared BASIC RAM");
                Press(Key.T); Frames(100);
                if(!auto) { Check(!tape.IsPlay && !Loaded(),"Replay also waits for manual Play"); tape.Play(); }
                remaining=1000; while(!Loaded() && remaining-- > 0) Frames(1);
                Shot("reloaded"); Check(Loaded(),"Second load after Stop/Rewind and reset");
                Check(tape.UseTraps==quick && tape.UseAutoPlay==auto,"Loader must not change host settings");
                tape.Eject(); Check(!tape.HasTape && !tape.IsPlay,"Eject leaves empty stopped slot");
                Console.WriteLine("PASS replay, stop, rewind, settings unchanged, eject");
            }
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { if(machine!=null) { machine.BusManager.Disconnect(); machine.Dispose(); } }
    }
}
