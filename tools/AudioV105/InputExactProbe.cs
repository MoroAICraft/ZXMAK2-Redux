using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using ZXMAK2.Engine.Cpu;
using ZXMAK2.Hardware.General;
using ZXMAK2.Host.Entities;
using ZXMAK2.Model.Tape.Entities;

// Run unchanged against baseline and candidate in separate processes. Compare
// transcripts, not a second implementation of the new algorithms.
internal static class InputExactProbe
{
    const BindingFlags F=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static object Get(object o,string name){return o.GetType().GetField(name,F).GetValue(o);}
    static void Set(object o,string name,object value){o.GetType().GetField(name,F).SetValue(o,value);}
    static Action Method(object o,string name){return (Action)Delegate.CreateDelegate(typeof(Action),o,o.GetType().GetMethod(name,F));}
    static IEnumerable<JoystickKeyAction> Lazy(List<JoystickKeyAction> a){foreach(var x in a)yield return x;}
    sealed class CustomList : List<JoystickKeyAction>, IEnumerable<JoystickKeyAction>
    {
        IEnumerator<JoystickKeyAction> IEnumerable<JoystickKeyAction>.GetEnumerator()
        { yield return new JoystickKeyAction {Binding="any",Key=SpeccyKey.Space,CapsShift=true}; }
    }
    static string Hash(MemoryStream stream){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","");}
    static int Main()
    {
        try {
            long reads=0, playing=0, joystick=0;var random=new Random(104);
            using(var tapeTranscript=new MemoryStream())using(var w=new BinaryWriter(tapeTranscript)) {
                foreach(bool evo in new[]{false,true})foreach(bool auto in new[]{false,true})foreach(bool media in new[]{false,true}) {
                    var tape=new TapeDevice();var cpu=new CpuUnit();Set(tape,"m_cpu",cpu);Set(tape,"m_isBaseConfTiming",evo);
                    tape.UseAutoPlay=auto;tape.UseTraps=false;
                    if(media){var block=new TapeBlock();for(int j=0;j<2500;j++)block.Periods.Add(2168);tape.Blocks.Add(block);}
                    var read=Method(tape,"detectorRead");var reset=Method(tape,"detectorReset");var frame=Method(tape,"detectorFrame");
                    byte[] regs=new byte[7];long tact=0;ushort pc=0x056b;
                    for(int i=0;i<16000;i++) {
                        if(i%719==0){reset();tape.Stop();}
                        int mode=(i/64)%8, index=(i/8)%7;
                        if(mode<4)regs[index]=unchecked((byte)(regs[index]+(mode%2==0?1:-1)));
                        else if(mode==4){regs[0]++;regs[1]++;}
                        else if(mode==5){regs[random.Next(7)]=(byte)random.Next(256);}
                        if(i%997==0)pc++;
                        int limit=evo?768:96;
                        int delta=mode==6?limit:mode==7?0:limit-1;
                        if(i%1009==0)delta=-1;
                        tact+=delta;cpu.Tact=tact;cpu.regs.PC=pc;
                        cpu.regs.A=regs[0];cpu.regs.B=regs[1];cpu.regs.C=regs[2];cpu.regs.D=regs[3];cpu.regs.E=regs[4];cpu.regs.H=regs[5];cpu.regs.L=regs[6];
                        read();if(i%3==0)frame();
                        w.Write((long)Get(tape,"m_lastInTact"));w.Write((int)Get(tape,"m_detectCounter"));w.Write((int)Get(tape,"m_detectTimeOut"));
                        w.Write((ushort)Get(tape,"m_lastPC"));w.Write(tape.IsPlay);w.Write(tape.CurrentBlock);w.Write(tape.Position);
                        w.Write((int)Get(tape,"m_waitEdge"));w.Write((long)Get(tape,"m_lastTact"));
                        var icon=Get(tape,"m_iconTape");w.Write((bool)icon.GetType().GetProperty("Visible").GetValue(icon,null));
                        if(tape.IsPlay)playing++;reads++;
                    }
                }
                Console.WriteLine("TAPE reads="+reads+" playing="+playing+" SHA256="+Hash(tapeTranscript));
                if(playing==0)throw new Exception("Autoplay not exercised");
            }
            using(var transcript=new MemoryStream())using(var w=new BinaryWriter(transcript)) {
                string[] bindings={"any","none","b:0","b:1","b:32","a:0:-","a:1:+","p:0:0","p:0:3",null,"","invalid","a:99:+"};
                var keys=(SpeccyKey[])Enum.GetValues(typeof(SpeccyKey));
                for(int trial=0;trial<100;trial++) {
                    var axes=new int[8];var buttons=new bool[32];var hats=new uint[4];
                    for(int i=0;i<8;i++)axes[i]=random.Next(-32768,32768);
                    for(int i=0;i<32;i++)buttons[i]=random.Next(2)==1;
                    for(int i=0;i<4;i++)hats[i]=trial%7==0?uint.MaxValue:(uint)random.Next(36000);
                    var input=trial%11==0?null:new JoystickInput(trial%5!=0,axes,buttons,hats);
                    var map=new JoystickMapping{DeadZone=random.Next(-20,120)};
                    var list=new List<JoystickKeyAction>();
                    for(int i=0;i<trial%65;i++)list.Add(new JoystickKeyAction{Key=keys[random.Next(keys.Length)],Binding=bindings[random.Next(bindings.Length)],CapsShift=random.Next(2)==0,SymbolShift=random.Next(2)==0});
                    foreach(var actions in new IEnumerable<JoystickKeyAction>[] {list,list.ToArray(),Lazy(list),new CustomList()})
                        for(int row=0;row<256;row++){w.Write(JoystickGameProfile.KeyboardMask((ushort)((row<<8)|0xfe),input,map,actions));joystick++;}
                }
                foreach(var actions in new IEnumerable<JoystickKeyAction>[] {null,new List<JoystickKeyAction>{null},new JoystickKeyAction[]{null}}) {
                    try{JoystickGameProfile.KeyboardMask(0,JoystickInput.Empty,new JoystickMapping(),actions);w.Write("NO_EXCEPTION");}
                    catch(Exception e){w.Write(e.GetType().FullName);}
                }
                Console.WriteLine("JOYSTICK checks="+joystick+" SHA256="+Hash(transcript));
            }
            Console.WriteLine("PASS input transcript generated; must match baseline, not merely run successfully");return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
