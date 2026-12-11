using System;
using System.IO;
using System.Xml;
using System.Drawing;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;
using ZXMAK2;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.General;
using ZXMAK2.Hardware.WinForms;
using ZXMAK2.Host.Presentation;
using ZXMAK2.Host.WinForms.Views;
using ZXMAK2.Mvvm;

static class StateProbe
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool ok,string text) { checks++; if(!ok) throw new Exception(text); }
    static object Field(object target,string name) { return target.GetType().GetField(name,Hidden).GetValue(target); }
    static object Call(object target,string name,params object[] args) { return target.GetType().GetMethod(name,Hidden).Invoke(target,args); }
    static void Set(MainViewModel model,string name,ICommand command) { typeof(MainViewModel).GetProperty(name).GetSetMethod(true).Invoke(model,new object[]{command}); }
    [STAThread] static int Main(string[] args)
    {
        try {
            PortableBootstrap.Initialize(); Application.EnableVisualStyles();
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MainView).TypeHandle);
            using(var machine=new Spectrum()) {
                var config=new XmlDocument(); config.Load(PortablePaths.ConfigFile("machines.config"));
                machine.BusManager.Init(machine,true); machine.BusManager.LoadConfigXmlChecked(config.SelectSingleNode("/Machines/Bus[@name='ZX-Evo BSconf']"));
                var tape=machine.BusManager.FindDevice<TapeDevice>();
                var model=(MainViewModel)FormatterServices.GetUninitializedObject(typeof(MainViewModel));
                typeof(BaseViewModel).GetField("_dependencyTree",Hidden).SetValue(model,new System.Collections.Generic.Dictionary<string,System.Collections.Generic.IEnumerable<string>>());
                foreach(string name in new[]{"CommandTapeLoad","CommandTapeEject","CommandTapePlay","CommandTapeStop","CommandTapeRewind","CommandTapeQuickLoad","CommandTapeAutoPlay","CommandTapeOpenPlayer"})
                    Set(model,name,new CommandDelegate((Action)delegate {}));
                Set(model,"CommandTapeQuickLoad",new CommandDelegate(state=>Call(model,"CommandTapeQuickLoad_OnExecute",state),state=>true));
                Set(model,"CommandTapeAutoPlay",new CommandDelegate(state=>Call(model,"CommandTapeAutoPlay_OnExecute",state),state=>true));
                Call(model,"SetTapeDevice",tape);
                using(var form=new TapeForm(tape)) {
                    var quick=(ToolStripButton)Field(form,"btnUseTraps"); var auto=(ToolStripButton)Field(form,"btnUseAutoPlay");
                    var play=(ToolStripButton)Field(form,"btnPlay");
                    foreach(bool q in new[]{false,true}) foreach(bool a in new[]{false,true}) {
                        tape.UseTraps=q; tape.UseAutoPlay=a;
                        Check(quick.Checked==q && auto.Checked==a,"Tape Player must follow device settings");
                        Check(model.CommandTapeQuickLoad.Checked==q && model.CommandTapeAutoPlay.Checked==a,"Host menu must follow direct setting changes");
                        Check(!play.Enabled,"Empty player must never enable Play");
                        model.CommandTapeQuickLoad.Execute(!q); model.CommandTapeAutoPlay.Execute(!a);
                        Check(tape.UseTraps==!q && quick.Checked==!q,"Host Quick Load -> player");
                        Check(tape.UseAutoPlay==!a && auto.Checked==!a,"Host Auto Play -> player");
                        quick.PerformClick(); auto.PerformClick();
                        Check(tape.UseTraps==q && model.CommandTapeQuickLoad.Checked==q,"Player Quick Load -> host");
                        Check(tape.UseAutoPlay==a && model.CommandTapeAutoPlay.Checked==a,"Player Auto Play -> host");
                        var doc=new XmlDocument(); doc.LoadXml("<Device/>"); tape.SaveConfigXml(doc.DocumentElement);
                        Check(bool.Parse(doc.DocumentElement.GetAttribute("useTraps"))==q && bool.Parse(doc.DocumentElement.GetAttribute("useAutoPlay"))==a,"XML persists both independent settings");
                        using(var restored=new Spectrum()) {
                            restored.BusManager.Init(restored,true); restored.BusManager.LoadConfigXmlChecked(config.SelectSingleNode("/Machines/Bus[@name='ZX-Evo BSconf']"));
                            var other=restored.BusManager.FindDevice<TapeDevice>(); other.LoadConfigXml(doc.DocumentElement);
                            Check(other.UseTraps==q && other.UseAutoPlay==a,"XML reload must restore settings"); restored.BusManager.Disconnect();
                        }
                    }
                    int states=0; tape.TapeStateChanged+=delegate{states++;};
                    tape.UseTraps=tape.UseTraps; tape.UseAutoPlay=tape.UseAutoPlay;
                    Check(states==0,"No event storm on unchanged settings");
                    tape.UseAutoPlay=false;
                    byte[] bytes=File.ReadAllBytes(args[0]); using(var stream=new MemoryStream(bytes)) machine.BusManager.LoadManager.GetSerializer(".tap").Deserialize(stream);
                    Check(play.Enabled,"Manual Play enabled with inserted tape and Auto Play OFF");
                    tape.UseAutoPlay=true; Check(!play.Enabled,"Manual Play disabled in automatic mode");
                    tape.UseAutoPlay=false; Check(play.Enabled,"Manual Play restored immediately");
                    tape.Eject(); Check(!play.Enabled,"Eject disables player Play");
                }
                Call(model,"SetTapeDevice",new object[]{null}); machine.BusManager.Disconnect();
            }
            // Exercise the real renderer with normal and DPI-sized image slots.
            Type rt=typeof(MainView).GetNestedType("TapeMenuRenderer",BindingFlags.NonPublic);
            Check(rt!=null,"Dedicated tape dropdown renderer");
            using(var view=new MainView(null)) {
                var button=(ToolStripSplitButton)Field(view,"_tapeButton");
                Console.WriteLine("ACTUAL dropdown renderer={0} mode={1}",button.DropDown.Renderer.GetType().FullName,button.DropDown.RenderMode);
                Check(button.DropDown.Renderer.GetType()==rt,"MainView actually uses tape renderer");
            }
            var renderer=(ToolStripRenderer)Activator.CreateInstance(rt,true);
            Directory.CreateDirectory(args[1]);
            foreach(int size in new[]{16,20,24,32}) {
                int height=(int)Math.Round(size*1.375);
                using(var item=new ToolStripMenuItem("Quick Load")) using(var glyph=new Bitmap(16,16)) using(var result=new Bitmap(200,height)) {
                    item.AutoSize=false; item.Size=new Size(200,height);
                    using(var g=Graphics.FromImage(glyph)) { g.Clear(Color.Transparent); ControlPaint.DrawMenuGlyph(g,new Rectangle(0,0,16,16),MenuGlyph.Checkmark,Color.Black,Color.Transparent); }
                    using(var g=Graphics.FromImage(result)) { g.Clear(Color.White); renderer.DrawItemCheck(new ToolStripItemImageRenderEventArgs(g,item,glyph,new Rectangle(4,0,size,size))); }
                    int top=height,bottom=-1;
                    for(int y=0;y<height;y++)for(int x=0;x<size+8;x++){var c=result.GetPixel(x,y);if(c.R<128&&c.G<128&&c.B<128){top=Math.Min(top,y);bottom=Math.Max(bottom,y);}}
                    Check(bottom>=top,"Visible standard check glyph size "+size);
                    double offset=(top+bottom)/2.0-(height-1)/2.0;
                    Check(Math.Abs(offset)<=size/8.0,"Check glyph centered size "+size+" offset="+offset);
                    result.Save(Path.Combine(args[1],"check-"+size+".png"));
                    Console.WriteLine("RENDER size={0} row={1} inkTop={2} inkBottom={3} offset={4}",size,height,top,bottom,offset);
                }
            }
            Console.WriteLine("PASS {0} settings, two-way command/player sync, persistence, empty slot and scaled renderer checks",checks); return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
