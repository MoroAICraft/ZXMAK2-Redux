using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Reflection;
using System.Runtime.Serialization;
using System.Collections.Generic;
using System.Windows.Forms;
using ZXMAK2;
using ZXMAK2.Dependency;
using ZXMAK2.Engine;
using ZXMAK2.Engine.Interfaces;
using ZXMAK2.Hardware.Evo;
using ZXMAK2.Hardware.General;
using ZXMAK2.Host.Interfaces;
using ZXMAK2.Host.Entities;
using ZXMAK2.Host.Presentation;
using ZXMAK2.Host.WinForms.Views;
using ZXMAK2.Mvvm;

static partial class ProfileProbe
{
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    static int checks;
    static readonly Host host=new Host();
    static readonly Messages messages=new Messages();
    static MachinesConfig templates=new MachinesConfig();
    static string Root {get{return PortablePaths.Root;}}
    static void Check(bool ok,string text) { if(!ok) throw new Exception(text); checks++; Console.WriteLine("PASS "+text); }
    static void Reject(Action action,string text) { bool failed=false;try{action();}catch{failed=true;}Check(failed,text); }
    static object Call(object target,string method,params object[] args) {return target.GetType().GetMethod(method,Hidden).Invoke(target,args);}
    static void Field(object target,string name,object value) {target.GetType().GetField(name,Hidden).SetValue(target,value);}
    static XmlNode Template(string name) {return templates.GetConfig(name).CloneNode(true);}
    static MainViewModel Model(VirtualMachine vm)
    {
        var m=(MainViewModel)FormatterServices.GetUninitializedObject(typeof(MainViewModel));
        typeof(BaseViewModel).GetField("_dependencyTree",Hidden).SetValue(m,new Dictionary<string,IEnumerable<string>>());
        Field(m,"m_vm",vm);Field(m,"m_userMessage",messages);
        foreach(var name in new[]{"CommandMachineSwitch","CommandTapePause","CommandTapeLoad","CommandTapeEject","CommandTapePlay","CommandTapeStop","CommandTapeRewind","CommandTapeQuickLoad","CommandTapeAutoPlay","CommandTapeOpenPlayer"})
            typeof(MainViewModel).GetProperty(name).GetSetMethod(true).Invoke(m,new object[]{new CommandDelegate((Action)delegate{})});
        return m;
    }
    static void Unchanged(Dictionary<string,byte[]> saved,string text)
    {
        foreach(var pair in saved) Check(pair.Value==null ? !File.Exists(pair.Key) : File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value),text+" "+Path.GetFileName(pair.Key));
    }
    static void Switch(VirtualMachine vm,string name) { vm.SwitchProfile(MachineProfiles.LoadMachineBus(name)); }
    static VirtualMachine Start() {var vm=new VirtualMachine(host,null);vm.InitProfile(MachineProfiles.StartupFile());return vm;}
    static void MainScenario()
    {
        var ids=templates.GetNames().Select(n=>MachineProfiles.GetId(templates.GetConfig(n))).ToArray();
        Check(ids.Distinct().Count()==ids.Length && ids.Length==23 && ids.Contains("TSConf"),"23 distinct stable template identities including TSConf");
        var vm=Start();
        Check(vm.ConfigFileName==MachineProfiles.FileForId("BaseConf"),"clean startup BaseConf profile");
        Check(!File.Exists(Path.Combine(Root,"ZXMAK2.vmz")),"no root VMZ generated");
        var cmos=vm.Bus.FindDevice<CmosPentEvo>(); cmos.DisplayMode=5;
        vm.Spectrum.BusManager.MasterVolume=73; vm.Bus.FindDevice<ITapeDevice>().UseTraps=false;
        vm.SaveConfig(); vm.Bus.FindDevice<IMemoryDevice>().RamPages[2][42]=123;
        var model=Model(vm);
        Call(model,"CommandMachineSwitch_OnExecute","PENTAGON 128K");
        Check(messages.Errors==0 && vm.Spectrum.BusManager.ProfileId=="Pentagon128","main menu switches profile");
        Check(vm.Bus.FindDevice<CmosPentEvo>()==null,"old device removed");
        vm.Spectrum.BusManager.MasterVolume=41;vm.SaveConfig();
        Switch(vm,"PENTAGON 512K");vm.Spectrum.BusManager.MasterVolume=51;vm.SaveConfig();
        Switch(vm,"ZX-Evo BSconf");
        Check(vm.Bus.FindDevice<CmosPentEvo>().DisplayMode==5 && vm.Spectrum.BusManager.MasterVolume==73,"BaseConf CMOS and settings restored");
        Check(!vm.Bus.FindDevice<ITapeDevice>().UseTraps,"BaseConf tape setting restored");
        Check(vm.Bus.FindDevice<IMemoryDevice>().RamPages[2][42]==0,"switch cold starts RAM");
        var other=MachineProfiles.Capture(MachineProfiles.FileForId("Pentagon512"));
        vm.DoReset();Check(vm.Bus.FindDevice<CmosPentEvo>().DisplayMode==5,"warm reset keeps CMOS");
        Check(model.ResetCmosState() && vm.Bus.FindDevice<CmosPentEvo>().DisplayMode==0,"CMOS reset active profile");
        Unchanged(other,"CMOS/warm resets preserve other profile");
        var activeCmos=vm.Bus.FindDevice<CmosPentEvo>();
        var originalState=activeCmos.PersistentStateFileName;
        Field(activeCmos,"m_fileName",Path.ChangeExtension(MachineProfiles.FileForId("Pentagon512"),"cmos"));
        Reject(()=>model.ResetCmosState(),"CMOS reset rejects stale path to another profile");
        Field(activeCmos,"m_fileName",originalState);
        Unchanged(other,"rejected stale path preserves other profile");
        using(var locked=new FileStream(originalState,FileMode.Open,FileAccess.Read,FileShare.None))
            Reject(()=>Switch(vm,"PENTAGON 128K"),"locked CMOS prevents switch before disconnect");
        var export=Path.Combine(Root,"Data","Saves","export.vmz");vm.SaveConfigAs(export);
        Check(vm.ConfigFileName==MachineProfiles.FileForId("BaseConf"),"export cannot redirect cached state paths");
        var bad=Template("PENTAGON 128K");((XmlElement)bad).SetAttribute("profileId","../BaseConf");
        Reject(()=>vm.SwitchProfile(bad),"reject traversal before mutation");
        Reject(()=>vm.SwitchProfile(Template("PENTAGON 512K"),true),"factory reset cannot target other profile");
        bad=Template("PENTAGON 512K");((XmlElement)bad.FirstChild).SetAttribute("type","Missing.Test.Device");
        // Select the actual element: whitespace nodes may precede it in templates.
        Unchanged(other,"invalid reset preserves other profile");
        Reject(()=>vm.SwitchProfile(bad),"failed device load rolls back");
        Check(vm.Spectrum.BusManager.ProfileId=="BaseConf" && vm.Spectrum.BusManager.IsConnected,"previous profile connected after failure");
        Unchanged(other,"failed switch restores target files");
        using(var locked=new FileStream(vm.ConfigFileName,FileMode.Open,FileAccess.Read,FileShare.None))
            Reject(()=>Switch(vm,"PENTAGON 128K"),"locked current VMZ prevents switching");
        Check(vm.Spectrum.BusManager.ProfileId=="BaseConf" && vm.Spectrum.BusManager.IsConnected,"save failure leaves active machine");
        // Exercise the second UI route without showing any windows.
        using(var form=new FormMachineSettings()) {
            form.Init(host,vm);
            var item=new ToolStripMenuItem();item.Tag=Template("PENTAGON 128K");
            Call(form,"ctxMenuWizardItem_Click",item,EventArgs.Empty);
            Call(form,"btnApply_Click",null,EventArgs.Empty);
        }
        Check(messages.Errors==0 && vm.Spectrum.BusManager.ProfileId=="Pentagon128" && vm.Spectrum.BusManager.MasterVolume==41,"settings wizard restores saved target profile");
        using(var form=new FormMachineSettings()) {
            form.Init(host,vm);var item=new ToolStripMenuItem();item.Tag=Template("QUORUM 64");
            Call(form,"ctxMenuWizardItem_Click",item,EventArgs.Empty);
        }
        Check(!File.Exists(MachineProfiles.FileForId("Quorum64")),"settings cancel does not create target profile");
        Check(!Model(vm).ResetCmosState(),"machine without resettable CMOS returns unavailable");
        var baseFiles=MachineProfiles.Capture(MachineProfiles.FileForId("BaseConf"));
        Check(Model(vm).PrepareFactoryReset(),"factory reset presentation path completes");
        vm=Start();
        Check(vm.Spectrum.BusManager.ProfileId=="Pentagon128" && vm.Spectrum.BusManager.MasterVolume==100,"restart stays on factory-reset machine");
        Unchanged(baseFiles,"factory reset preserves BaseConf");
        Switch(vm,"ZX-Evo BSconf");
        vm.Bus.FindDevice<CmosPentEvo>().DisplayMode=7;
        vm.SwitchProfile(Template("ZX-Evo BSconf"),true);
        Check(vm.Bus.FindDevice<CmosPentEvo>().DisplayMode==0 && vm.Spectrum.BusManager.MasterVolume==100,"BaseConf factory reset defaults");
        Unchanged(other,"BaseConf factory reset preserves Pentagon512");
        vm.Dispose();
    }
    static void Legacy(string name,bool collision)
    {
        var xml=MachineProfiles.FromBus(Template(name));xml.DocumentElement.RemoveAttribute("pathsRelativeTo");xml.DocumentElement["Bus"].RemoveAttribute("profileId");
        xml.DocumentElement["Bus"].SetAttribute("masterVolume","67");
        var path=Path.Combine(Root,"ZXMAK2.vmz");xml.Save(path);
        byte[] bytes=Enumerable.Range(0,256).Select(i=>(byte)i).ToArray();File.WriteAllBytes(Path.ChangeExtension(path,"cmos"),bytes);
        var old=MachineProfiles.Capture(path);
        var id=MachineProfiles.GetId(xml.DocumentElement["Bus"]);
        if(collision){var target=MachineProfiles.EnsureMachine(name);var newer=MachineProfiles.Read(target);newer.DocumentElement["Bus"].SetAttribute("masterVolume","38");newer.Save(target);}
        var startup=MachineProfiles.StartupFile();
        Check(startup==MachineProfiles.FileForId(id),"legacy selected correct machine");
        if(!collision) Check(File.ReadAllBytes(Path.ChangeExtension(startup,"cmos")).SequenceEqual(bytes),"migration preserves CMOS bytes");
        Unchanged(old,"legacy originals retained for rollback");
        Check(Directory.GetFiles(Path.Combine(Root,"Data","Backups","Legacy-Profiles"),"*.vmz",SearchOption.AllDirectories).Length==1,"legacy backup exists");
        var vm=Start();Check(vm.Spectrum.BusManager.MasterVolume==(collision?38:67),"existing profile wins or legacy setting imports");
        vm.SwitchProfile(Template(name),true);vm.Dispose();
        vm=Start();Check(vm.Spectrum.BusManager.MasterVolume==100,"factory restart cannot reimport legacy root");vm.Dispose();
    }
    static void Media(bool relocated)
    {
        if(!relocated) {
            Directory.CreateDirectory(Path.Combine(Root,"TestMedia","Folder"));File.WriteAllText(Path.Combine(Root,"TestMedia","Folder","hello.txt"),"hello");
            File.WriteAllBytes(Path.Combine(Root,"root.sd"),new byte[1024*1024]);
            var file=MachineProfiles.EnsureMachine("ZX-Evo BSconf");var xml=MachineProfiles.Read(file);
            var sd=(XmlElement)xml.SelectSingleNode("//Device[contains(@type,'ZsdPentEvo')]");sd.SetAttribute("sdSource","HostFolder");sd.SetAttribute("sdPath","TestMedia/Folder");
            var ide=(XmlElement)xml.SelectSingleNode("//Device[contains(@type,'IdePentEvo')]");ide.SetAttribute("ideConfigured","true");ide.SetAttribute("ideImage","root.sd");
            xml.Save(file);MachineProfiles.Select(file);
        }
        var vm=Start();var device=vm.Bus.FindDevice<ZsdPentEvo>();
        Check(device.IsMediaMounted && device.ConfiguredSourcePath==Path.Combine(Root,"TestMedia","Folder"),"SD folder resolves from EXE root");
        Check(vm.Bus.FindDevice<IdePentEvo>().HardDisk.FileName==Path.Combine(Root,"root.sd"),"HDD in EXE root resolves outside Config");
        Switch(vm,"PENTAGON 128K");Switch(vm,"ZX-Evo BSconf");
        Check(vm.Bus.FindDevice<ZsdPentEvo>().IsMediaMounted,"media remounts on return to profile");
        vm.SaveConfig();var result=MachineProfiles.Read(vm.ConfigFileName);
        Check(!result.OuterXml.Contains(Root),"stored internal paths remain relative");vm.Dispose();
        if(relocated) {
            var file=MachineProfiles.StartupFile();var xml=MachineProfiles.Read(file);
            ((XmlElement)xml.SelectSingleNode("//Device[contains(@type,'ZsdPentEvo')]")).SetAttribute("sdPath",Path.Combine(Path.GetPathRoot(Root),"__missing_v108_test_media__"));xml.Save(file);
            vm=Start();Check(!vm.Bus.FindDevice<ZsdPentEvo>().IsMediaMounted && messages.Errors==0,"missing external SD starts with empty slot");vm.Dispose();
        }
    }
    static void ImportAndFlash()
    {
        var vm=Start();vm.Bus.FindDevice<CmosPentEvo>().DisplayMode=4;vm.SaveConfig();
        Call(vm.Bus.FindDevice<CmosPentEvo>(),"SaveEeprom");
        var saved=MachineProfiles.Capture(vm.ConfigFileName);
        var external=Path.Combine(Directory.GetParent(Root).FullName,"external-import-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(external);
        var file=Path.Combine(external,"legacy.vmz");var xml=MachineProfiles.FromBus(Template("PENTAGON 128K"));
        xml.DocumentElement.RemoveAttribute("pathsRelativeTo");xml.DocumentElement["Bus"].SetAttribute("masterVolume","39");xml.Save(file);
        File.WriteAllBytes(Path.ChangeExtension(file,"nvram"),new byte[]{1,2,3});
        vm.OpenConfig(file);
        Check(vm.ConfigFileName==MachineProfiles.FileForId("Pentagon128") && vm.Spectrum.BusManager.MasterVolume==39,"external config imports into its machine profile");
        Check(File.ReadAllBytes(Path.ChangeExtension(vm.ConfigFileName,"nvram")).SequenceEqual(new byte[]{1,2,3}),"import carries sidecar state");
        Unchanged(saved,"import does not change inactive BaseConf");
        var export=Path.Combine(Root,"Data","Saves","profile.vmz");vm.SaveConfigAs(export);
        Switch(vm,"ZX-Evo BSconf");vm.OpenConfig(export);
        Check(vm.Spectrum.BusManager.ProfileId=="Pentagon128","new root-relative config reimports");
        var card=new ZxmMoonSoundDevice();var rom=new byte[2*1024*1024];
        Field(card,"m_flashDirectory",Path.ChangeExtension(vm.ConfigFileName,"flash"));
        var a=(string)Call(card,"GetFlashPath",rom);
        Switch(vm,"ZX-Evo BSconf");Field(card,"m_flashDirectory",Path.ChangeExtension(vm.ConfigFileName,"flash"));
        var b=(string)Call(card,"GetFlashPath",rom);
        Check(a!=b && a.Contains("Pentagon128") && b.Contains("BaseConf"),"MoonSound flash location isolated by active profile");
        Field(card,"m_flashDirectory",null);Check((string)Call(card,"GetFlashPath",rom)=="","settings sandbox cannot persist flash");vm.Dispose();
    }
    static void AllMachines()
    {
        var vm=Start();
        foreach(var name in templates.GetNames())
        {
            Switch(vm,name);
            Check(vm.Spectrum.BusManager.ProfileId==MachineProfiles.GetId(templates.GetConfig(name)),"profile connects: "+name);
            vm.Spectrum.BusManager.MasterVolume=64;vm.SaveConfig();
        }
        foreach(var name in templates.GetNames())
        {
            Switch(vm,name);
            Check(vm.Spectrum.BusManager.MasterVolume==64,"profile restored: "+name);
        }
        vm.Dispose();
    }
    [STAThread] static int Main(string[] args)
    {
        try{
            PortableBootstrap.Initialize();Application.EnableVisualStyles();
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MainView).TypeHandle);
            Locator.Resolve<IResolver>().RegisterInstance<IUserMessage>(null,messages);
            Locator.Resolve<IResolver>().RegisterInstance<IUserQuery>(null,new Query());
            templates.Load();
            if(args[0]=="profiles")MainScenario();
            else if(args[0]=="legacy")Legacy("ZX-Evo BSconf",false);
            else if(args[0]=="legacy-pentagon")Legacy("PENTAGON 512K",false);
            else if(args[0]=="collision")Legacy("ZX-Evo BSconf",true);
            else if(args[0]=="media"||args[0]=="relocated")Media(args[0]=="relocated");
            else if(args[0]=="import-flash")ImportAndFlash();
            else if(args[0]=="all-machines")AllMachines();
            else throw new Exception("Unknown scenario");
            Check(messages.Errors==0,"no hidden user-facing errors");Console.WriteLine("PASS "+checks+" profile checks / "+args[0]);return 0;
        }catch(Exception ex){Console.WriteLine(ex);return 1;}
    }
    sealed class Messages:IUserMessage {
        public int Errors;public void ErrorDetails(Exception e){Error(e);}public void Error(Exception e){Errors++;Console.WriteLine(e);}public void Error(string s,params object[] v){Errors++;Console.WriteLine(s,v);}
        public void Warning(Exception e){Error(e);}public void Warning(string s,params object[] v){Error(s,v);}public void Info(string s,params object[] v){}
    }
    sealed class Query:IUserQuery,IActionUserQuery {
        public DlgResult ShowActions(string a,string b,string c,string d,string e){return DlgResult.No;}
        public DlgResult Show(string a,string b,DlgButtonSet c,DlgIcon d){return DlgResult.Yes;}
        public object ObjectSelector(object[] a,string b){return null;}public bool QueryText(string a,string b,ref string c){return false;}public bool QueryValue(string a,string b,string c,ref int d,int e,int f){return false;}
    }
    sealed class Host:IHostService {
        public IHostKeyboard Keyboard{get{return null;}}public IHostMouse Mouse{get{return null;}}public IHostJoystick Joystick{get{return null;}}
        public SyncSource SyncSource{get;set;}public int SampleRate{get{return 44100;}}public bool IsCaptured{get{return false;}}public IMediaRecorder MediaRecorder{get;set;}
        public bool CheckSyncSourceSupported(SyncSource s){return true;}public void PushFrame(IFrameInfo i,IFrameVideo v,IFrameSound s){}public void CancelPush(){}public void Capture(){}public void Uncapture(){}public void Dispose(){}
    }
}
