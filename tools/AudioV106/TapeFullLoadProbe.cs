using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Xml;
using ZXMAK2;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.General;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Interfaces;

// Real ROM 0556 pulse loading, no instant-tape traps and no replacement of the
// loader. The RAM harness invokes the existing ROM twice (header/data), then
// records its carry result. This is direct ROM entry, NOT a UI Tape Load test.
// Only a newly-created private runtime and generated fixture are used.
internal static class TapeFullLoadProbe
{
    private sealed class Keys : IKeyboardState
    {
        internal Key? Held;
        public bool this[Key key] { get { return Held == key; } }
    }
    private static readonly Keys keys = new Keys();
    private static Spectrum machine;
    private static ulong ioHash = 14695981039346656037UL, ioCount;
    private static ulong pcmHash = 14695981039346656037UL;
    private static long samples, nonzeroSamples;
    private static int pcmLow, pcmHigh;

    // Test input only. The original fixture let RTC time influence the ERS
    // boot path: even repeated v105 runs yielded two different PCM/I/O hashes.
    // Use the same frozen CMOS response as the established NedoProfileProbe.
    private static void FreezeRtc()
    {
        var cmos=machine.BusManager.FindDevice<CmosPentEvo>();
        var memory=machine.BusManager.FindDevice<MemoryPentEvo>();
        if(cmos==null||memory==null)return;
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var events=((IBusManager)machine.BusManager).Events;
        var reads=(BusReadIoProc[])events.GetType().GetField("m_mapReadPort",flags).GetValue(events);
        var addr=typeof(CmosPentEvo).GetField("addr",flags);
        var cache=new Dictionary<BusReadIoProc,BusReadIoProc>();
        for(int i=0;i<reads.Length;i++){
            var old=reads[i];if(old==null)continue;BusReadIoProc replacement;
            if(!cache.TryGetValue(old,out replacement)){
                foreach(BusReadIoProc callback in old.GetInvocationList()){
                    BusReadIoProc original=callback;
                    if(original.Target!=cmos||original.Method.Name!="RdPortF7"){replacement+=original;continue;}
                    replacement+=delegate(ushort p,ref byte v,ref bool h){
                        original(p,ref v,ref h);bool shadow=cmos.SHADOW;
                        if((shadow?(p&0x0100)!=0:(p&0x0100)==0)||!(shadow||memory.CMOSEN)||(p&0x4000)!=0)return;
                        switch((byte)addr.GetValue(cmos)){
                            case 0x00:case 0x02:v=0;break;case 0x04:v=0x12;break;
                            case 0x06:v=5;break;case 0x07:v=0x13;break;
                            case 0x08:v=0x11;break;case 0x09:v=0x26;break;case 0x0c:v=0x0c;break;
                        }
                    };
                }
                cache.Add(old,replacement);
            }
            reads[i]=replacement;
        }
        Console.WriteLine("FIXTURE RTC frozen; production clock unchanged.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    private static void HashIo(bool write, ushort port, byte value)
    {
        unchecked
        {
            ioHash = (ioHash ^ (write ? 1UL : 0UL)) * 1099511628211UL;
            ioHash = (ioHash ^ port) * 1099511628211UL;
            ioHash = (ioHash ^ value) * 1099511628211UL;
            ioHash = (ioHash ^ (ulong)machine.CPU.Tact) * 1099511628211UL;
            ioHash = (ioHash ^ machine.CPU.regs.PC) * 1099511628211UL;
            ioCount++;
        }
    }
    private static void Frames(int count, bool capture)
    {
        var keyboard = machine.BusManager.FindDevice<KeyboardDevice>();
        var cmos = machine.BusManager.FindDevice<CmosPentEvo>();
        for (int f = 0; f < count; f++)
        {
            if (keyboard != null) keyboard.KeyboardState = keys;
            if (cmos != null) cmos.KeyboardState = keys;
            machine.ExecuteFrame();
            var pcm = machine.BusManager.SoundFrame.GetBuffer();
            if (!capture) continue;
            foreach (uint value in pcm)
            {
                unchecked { pcmHash = (pcmHash ^ value) * 1099511628211UL; }
                pcmLow = Math.Min(pcmLow, (short)value);
                pcmHigh = Math.Max(pcmHigh, (short)value);
                if (value != 0) nonzeroSamples++;
                samples++;
            }
        }
    }
    private static void Press(Key key)
    {
        keys.Held = key; Frames(8, false);
        keys.Held = null; Frames(8, false);
    }
    private static void WriteBlock(Stream output, byte[] data)
    {
        output.WriteByte((byte)data.Length);
        output.WriteByte((byte)(data.Length >> 8));
        output.Write(data, 0, data.Length);
    }
    private static byte[] Block(byte flag, byte[] bytes)
    {
        byte[] result = new byte[bytes.Length + 2];
        result[0] = flag;
        Array.Copy(bytes, 0, result, 1, bytes.Length);
        for (int i = 0; i < result.Length - 1; i++)
            result[result.Length - 1] ^= result[i];
        return result;
    }
    private static byte[] Header(int length)
    {
        var header = new byte[17];
        header[0] = 3; // CODE
        System.Text.Encoding.ASCII.GetBytes("V99PULSES ").CopyTo(header, 1);
        header[11] = (byte)length; header[12] = (byte)(length >> 8);
        header[13] = 0; header[14] = 0xC1;
        header[15] = 0; header[16] = 0x80;
        return header;
    }
    private static byte[] Payload()
    {
        var bytes = new byte[1024]; uint random = 0x56CC0021;
        for (int i = 0; i < bytes.Length; i++)
        {
            random = unchecked(random * 1664525 + 1013904223);
            bytes[i] = i < 256 ? (byte)i : (byte)(random >> 24);
        }
        return bytes;
    }
    private static byte[] Harness()
    {
        var code = new List<byte>(new byte[] {
            0xF3, 0x31,0x00,0xB8,      // DI; LD SP,B800
            0xDD,0x21,0x00,0xC0,       // LD IX,C000 (17-byte header)
            0x11,0x11,0x00, 0xAF,0x37, // LD DE,17; XOR A; SCF
            0xCD,0x56,0x05,            // CALL existing ROM LD-BYTES
            0xD2,0,0,                  // JP NC,failure
            0xDD,0x21,0x00,0xC1,       // LD IX,C100 (1024-byte data)
            0x11,0x00,0x04, 0x3E,0xFF,0x37,
            0xCD,0x56,0x05,
            0xD2,0,0,
            0x3E,0xA5,0x32,0x00,0xB0,0xF3,0x18,0xFE
        });
        ushort failure = (ushort)(0x8000 + code.Count);
        code[17] = (byte)failure; code[18] = (byte)(failure >> 8);
        code[33] = (byte)failure; code[34] = (byte)(failure >> 8);
        code.AddRange(new byte[] {0x3E,0xE1,0x32,0x00,0xB0,0xF3,0x18,0xFE});
        return code.ToArray();
    }
    private static string Sha(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }
    private static byte[] Read(IMemoryDevice memory, int address, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++) bytes[i] = memory.RDMEM_DBG((ushort)(address + i));
        return bytes;
    }
    [STAThread] private static int Main(string[] args)
    {
        System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            PortableBootstrap.Initialize();
            Check(args.Length == 2, "Usage: TapeFullLoadProbe profile output-directory");
            string profile = args[0]; string output = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(output);
            var config = new XmlDocument(); config.Load(PortablePaths.ConfigFile("machines.config"));
            var bus = config.SelectSingleNode("/Machines/Bus[@name='" + profile + "']");
            Check(bus != null, "Missing profile " + profile);
            Check(bus.SelectNodes(".//@sdPath|.//@sdImage|.//@hostFolder|.//@ideImage|.//@fileName|.//@neoGsSdImage").Count == 0,
                "Fixture profile contains external media");
            machine = new Spectrum(); machine.BusManager.Init(machine, true);
            machine.BusManager.LoadConfigXmlChecked(bus);
            FreezeRtc();
            machine.DebugReset(); Frames(200, false);
            if (profile == "ZX-Evo BSconf") { Press(Key.I); Frames(100, false); }
            var memory = machine.BusManager.FindDevice<IMemoryDevice>();
            var tape = machine.BusManager.FindDevice<ITapeDevice>();
            Check(memory != null && tape != null, "Missing memory/tape");
            Check(memory.IsRom48, String.Format("48K ROM not selected: PC={0:X4}", machine.CPU.regs.PC));
            Console.WriteLine("BOOT profile={0} PC={1:X4} ROM48={2} tapeMultiplier={3}",
                profile, machine.CPU.regs.PC, memory.IsRom48, tape.TapePulseClockMultiplier);
            byte[] payload = Payload(), header = Header(payload.Length), image;
            using (var stream = new MemoryStream())
            {
                WriteBlock(stream, Block(0, header)); WriteBlock(stream, Block(255, payload)); image = stream.ToArray();
            }
            File.WriteAllBytes(Path.Combine(output, "generated-full-load.tap"), image);
            using (var stream = new MemoryStream(image))
                machine.BusManager.LoadManager.GetSerializer(".tap").Deserialize(stream);
            tape.UseTraps = false; tape.UseAutoPlay = false; tape.CurrentBlock = 0;
            var tapeRenderer = tape as ISoundRenderer;
            if (tapeRenderer != null) tapeRenderer.Volume = 5;
            Check(tape.Blocks.Count == 2 && !tape.UseTraps, "Full pulse fixture/traps configuration");
            for (int i = 0; i < 0x600; i++) memory.WRMEM_DBG((ushort)(0xC000 + i), 0xCC);
            byte[] code = Harness();
            for (int i = 0; i < code.Length; i++) memory.WRMEM_DBG((ushort)(0x8000 + i), code[i]);
            memory.WRMEM_DBG(0xB000, 0);
            machine.CPU.regs.PC = 0x8000; machine.CPU.regs.IY = 0x5C3A;
            machine.CPU.IFF1 = machine.CPU.IFF2 = false;
            var oldRead = machine.CPU.RDPORT; var oldWrite = machine.CPU.WRPORT;
            machine.CPU.RDPORT = delegate(ushort port) { byte value = oldRead(port); HashIo(false, port, value); return value; };
            machine.CPU.WRPORT = delegate(ushort port, byte value) { oldWrite(port, value); HashIo(true, port, value); };
            tape.Play();
            AppDomain.MonitoringIsEnabled = true;
            long allocatedBefore = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
            int gcBefore = GC.CollectionCount(0), frames = 0;
            long firstTact = machine.CPU.Tact;
            var watch = Stopwatch.StartNew();
            while (memory.RDMEM_DBG(0xB000) == 0 && frames < 2500 && watch.Elapsed.TotalSeconds < 100)
            {
                Frames(1, true); frames++;
                if (frames % 250 == 0)
                    Console.WriteLine("LOAD frame={0} PC={1:X4} block={2} pulse={3} IX={4:X4} DE={5:X4}",
                        frames, machine.CPU.regs.PC, tape.CurrentBlock, tape.Position, machine.CPU.regs.IX, machine.CPU.regs.DE);
            }
            watch.Stop();
            long allocated = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - allocatedBefore;
            byte marker = memory.RDMEM_DBG(0xB000);
            byte[] actual = Read(memory, 0xC100, payload.Length);
            byte[] actualHeader = Read(memory, 0xC000, header.Length);
            Console.WriteLine("RESULT marker={0:X2} frames={1} emulated_tacts={2} wall_ms={3:F3} allocated={4} gc0={5} pc={6:X4}",
                marker, frames, machine.CPU.Tact - firstTact, watch.Elapsed.TotalMilliseconds, allocated, GC.CollectionCount(0) - gcBefore, machine.CPU.regs.PC);
            Console.WriteLine("PAYLOAD expected={0} actual={1}", Sha(payload), Sha(actual));
            Console.WriteLine("IOHASH count={0} hash={1:X16}; PCM samples={2} nonzero={3} range={4}..{5} hash={6:X16}",
                ioCount, ioHash, samples, nonzeroSamples, pcmLow, pcmHigh, pcmHash);
            Check(marker == 0xA5, "ROM loader returned failure or did not finish");
            Check(payload.SequenceEqual(actual) && header.SequenceEqual(actualHeader), "Header or payload RAM differs");
            Check(frames > 300 && ioCount > 100000 && pcmHigh - pcmLow > 100, "Expected full pulse loading/audio not observed");
            Check(!tape.UseTraps, "Tape traps unexpectedly enabled");
            Console.WriteLine("PASS full standard-speed header/data ROM pulse loading; exact1024byte payload; no trap/instant load.");
            Console.WriteLine("LIMIT: direct RAM harness CALL0556, not Tape Load menu; headless PCM/IO, no Windows endpoint/listening or real-time pacing proof; costs include hash instrumentation.");
            tape.Stop(); machine.BusManager.Disconnect(); machine.Dispose(); machine = null;
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { if (machine != null) { try { machine.BusManager.Disconnect(); machine.Dispose(); } catch { } } }
    }
}
