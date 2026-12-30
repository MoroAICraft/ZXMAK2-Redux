using System;
using System.IO;
using System.Xml;
using System.Linq;
using System.Text;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using ZXMAK2;
using ZXMAK2.Dependency;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.General;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.WinForms.Views;
using ZXMAK2.Host.WinForms.Tools;
using ZXMAK2.Host.WinForms.Views.Configuration.Devices;
using ZXMAK2.Serializers.TapeSerializers;

static partial class ProfileProbe
{
    internal static int timingIssues;
    static Spectrum Guest193(string name)
    {
        var config=Template(name);
        if (config.SelectNodes(".//@sdPath|.//@sdImage|.//@hostFolder|.//@ideImage|.//@fileName|.//@neoGsSdImage").Count!=0)
            throw new Exception("Require clean, isolated profiles only.");
        var guest=new Spectrum();
        guest.BusManager.Init(guest,true);
        guest.BusManager.LoadConfigXmlChecked(config);
        return guest;
    }
    static void Cd193(string name)
    {
        using(var ga=Guest193(name))
        using(var gb=Guest193(name))
        {
            var live=ga.BusManager;
            var pending=gb.BusManager;
            try
            {
                var a=live.FindDevice<IdePentEvo>();
                var b=pending.FindDevice<IdePentEvo>();
                Check(a!=null && b!=null && a.Volume==100 && !a.IsOpticalDeviceConnected && !b.IsOpticalDeviceConnected,name+" default CD volume 100, no host drive mounted");
                using(var control=new CtlSettingsIdePentEvo())
                {
                    control.Init(pending,null,b);
                    var value=(NumericUpDown)control.GetType().GetField("m_cdVolume",Hidden).GetValue(control);
                    Check(!value.Enabled && value.Value==100 && value.Minimum==0 && value.Maximum==100,name+" disconnected CD control disabled, range 0 to 100");
                    // Set disabled control by code solely to exercise Apply without opening a physical drive.
                    value.Value=37;
                    Check(a.Volume==100 && b.Volume==100,name+" pending control edit leaves live volume unchanged");
                    control.Apply();
                }
                Check(b.Volume==37 && a.Volume==100 && !MachineSettingsPolicy.SoundHardwareChanged(live,pending) &&
                    MachineSettingsPolicy.TryApplyVolumes(live,pending) && a.Volume==37 && !a.IsOpticalDeviceConnected,
                    name+" volume propagated through settings policy without reconnect");
                var d=new XmlDocument();var node=d.CreateElement("Device");a.SaveConfigXml(node);
                var restored=new IdePentEvo();
                restored.LoadConfigXml(node);
                Check(restored.Volume==37 && !restored.IsOpticalDeviceConnected,name+" CD gain XML round trip");
                foreach(int value in new[]{-4,0,100,150})
                {
                    node.SetAttribute("volume",value.ToString());restored.LoadConfigXml(node);
                    Check(restored.Volume==Math.Max(0,Math.Min(100,value)),name+" gain bound "+value);
                }
            }
            finally {pending.Disconnect();live.Disconnect();}
        }
    }
    static byte[] Wav193(int rate,int channels,int bits,int[] pulses)
    {
        using(var ms=new MemoryStream())using(var w=new BinaryWriter(ms))
        {
            int align=channels*bits/8;
            int size=align*(pulses.Sum()+4);
            w.Write(Encoding.ASCII.GetBytes("RIFF"));w.Write(size+36);w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));w.Write(16);w.Write((short)1);
            w.Write((short)channels);w.Write(rate);w.Write(rate*align);w.Write((short)align);w.Write((short)bits);
            w.Write(Encoding.ASCII.GetBytes("data"));w.Write(size);
            bool high=false;
            foreach(var width in pulses.Concat(new[]{4}))
            {
                for(int s=0;s<width;s++)for(int ch=0;ch<channels;ch++)
                {
                    bool v=ch==0?high:true;
                    if(bits==8)w.Write((byte)(v?240:16));else w.Write((short)(v?12000:-12000));
                }
                high=!high;
            }
            return ms.ToArray();
        }
    }
    static byte[] Csw193(int rate,int[] pulses,int version)
    {
        using(var ms=new MemoryStream())using(var w=new BinaryWriter(ms))
        {
            w.Write(Encoding.ASCII.GetBytes("Compressed Square Wave"));w.Write((byte)26);w.Write((byte)version);w.Write((byte)1);
            if(version==1){w.Write((ushort)rate);w.Write((byte)1);w.Write(new byte[4]);}
            else{w.Write(rate);w.Write(pulses.Length);w.Write((byte)1);w.Write(new byte[18]);}
            foreach(var width in pulses){if(width<256)w.Write((byte)width);else{w.Write((byte)0);w.Write(width);}}
            return ms.ToArray();
        }
    }
    static void Edges193(Spectrum guest,TapeDevice tape,int rate,int[] lengths,string label)
    {
        Check(tape.HasTape && !tape.IsPlay && tape.CurrentBlock==0 && tape.Blocks.Count==1 && tape.Blocks[0].Count>=lengths.Length,label+" decoded pulses");
        tape.Play();long start=guest.CPU.Tact;
        var edge=(Func<long,bool>)Delegate.CreateDelegate(typeof(Func<long,bool>),tape,typeof(TapeDevice).GetMethod("tape_bit",Hidden));
        bool state=edge(start);
        int multi=tape.TapePulseClockMultiplier;
        int clock=tape.TactsPerSecond;
        long now=start;
        int mismatches=0;
        for(int i=0;i<lengths.Length;i++)
        {
            long pulseStart=now;
            double expected=lengths[i]*(clock/(double)rate);
            while(edge(++now)==state)
                if(now-pulseStart>expected*10+128)throw new Exception(label+" no transition at "+i);
            state=!state;
            if(Math.Abs(now-pulseStart-expected)>multi) mismatches++;
        }
        Check(tape.Blocks[0].Count>=lengths.Length,label+" measured all six transitions");
        if(tape.IsPlay) {
            Console.WriteLine("OBS {0} end-of-file tail extends to a separate interval",label);
            edge(now+clock/10);
        }
        Check(!tape.IsPlay && tape.CurrentBlock==0,label+" end-of-tape stop and rewind");
        if(mismatches!=0) timingIssues++;
        Console.WriteLine(String.Format(System.Globalization.CultureInfo.InvariantCulture,
            "{0} {1} tacts_per_second={2} multiplier={3} expected_seconds={4:F6} observed_frame_seconds_at_50hz={5:F6} measured_tacts={6} ratio={7:F4} wrong_edges={8}",
            mismatches==0?"TIMING_OK":"TIMING_MISMATCH",label,clock,multi,lengths.Sum()/(double)rate,
            (now-start)/(double)clock,now-start,(now-start)*(double)rate/(clock*(double)lengths.Sum()),mismatches));
        tape.Play();tape.Stop();tape.Rewind();tape.Play();
        Check(tape.IsPlay && tape.CurrentBlock==0 && !tape.UseTraps && !tape.UseAutoPlay,label+" manual stop, rewind, restart");
        tape.Eject();Check(!tape.HasTape && !tape.IsPlay,label+" eject");
    }
    static void Tape193(string name)
    {
        using(var guest=Guest193(name))
        {
            try
            {
                var tape=guest.BusManager.FindDevice<TapeDevice>();
                if(tape==null){Console.WriteLine("SKIP {0} no tape device",name);return;}
                tape.UseTraps=false;tape.UseAutoPlay=false;
                int[] lengths={12,25,42,19,300,22};
                foreach(int rate in new[]{22050,44100,48000})
                {
                    int ch=rate==22050?1:2;
                    using(var s=new MemoryStream(Wav193(rate,ch,ch*8,lengths)))new WavSerializer(tape).Deserialize(s);
                    Edges193(guest,tape,rate,lengths,name+" WAV "+rate+" Hz "+(ch*8)+" bit "+ch+" ch");
                }
                foreach(int ver in new[]{1,2})
                {
                    using(var s=new MemoryStream(Csw193(44100,lengths,ver)))new CswSerializer(tape).Deserialize(s);
                    Edges193(guest,tape,44100,lengths,name+" CSW v"+ver+" RLE 44100 Hz");
                }
            }
            finally {guest.BusManager.Disconnect();}
        }
    }
    internal static void TestMedia193()
    {
        PortableBootstrap.Initialize();Application.EnableVisualStyles();
        RuntimeHelpers.RunClassConstructor(typeof(MainView).TypeHandle);
        Locator.Resolve<IResolver>().RegisterInstance<IUserMessage>(null,messages);
        Locator.Resolve<IResolver>().RegisterInstance<IUserQuery>(null,new Query());templates.Load();
        foreach(var name in new[]{"ZX-Evo BSconf","ZX-Evo TS-Conf"}) Cd193(name);
        foreach(var name in new[]{"ZX Spectrum 48","ZX-Evo BSconf","ZX-Evo TS-Conf"}) Tape193(name);
        Check(messages.Errors==0,"No hidden errors");
    }
}
static class EntryMedia
{
    [STAThread] public static int Main(string[] args)
    {
        try{ProfileProbe.TestMedia193();return ProfileProbe.timingIssues==0?0:2;}
        catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
}
