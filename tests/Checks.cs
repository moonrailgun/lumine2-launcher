using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lumine {
internal static class Checks {
    static void CheckPresentSamples(){
        var sample=new PresentSamples(42);
        sample.Read("Application,ProcessID,SwapChainAddress,TimeInSeconds");
        Require(!sample.Read("other.exe,9,1,1.0"),"game PID filter");
        Require(!sample.Read("game,client.exe,42,0,NaN"),"invalid event clock");
        for(int i=0;i<121;i++){
            string time=(i/60.0).ToString("R",System.Globalization.CultureInfo.InvariantCulture);
            sample.Read("game,client.exe,42,0,"+time);
            if(i%2==0)sample.Read("game,client.exe,42,1,"+time);
        }
        Require(Math.Abs(1000/sample.FrameMs()-60)<0.01,"dominant swap chain without double counting");
        sample.Read("game.exe,42,1,10");
        Require(sample.FrameMs()==0,"old frames expire");
        var settings=Storage.Json.Deserialize<Settings>("{}");
        Require(settings.showGameFps && settings.showFrameTime && settings.showInferenceMs,"defaults for older installations");
        settings.showGameFps=false;
        Require(!Storage.Json.Deserialize<Settings>(Storage.Json.Serialize(settings)).showGameFps,"explicitly disabled FPS");
    }
    class Reporter : IProgress<Transfer> {
        public long Done;
        public CancellationTokenSource Stop;
        public void Report(Transfer t){Done=t.Done;if(Stop!=null && t.Done>=20*1024*1024)Stop.Cancel();}
    }
    static void CheckDiagnostics() {
        var release=new Release {revision="1234567890",files=new[]{new WeightFile{name="shard",size=100}}};
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"lumine-disk-"+Guid.NewGuid().ToString("N")));
        try {
            Require(ModelDownload.Measure(dir.FullName,release).ToDownload==100,"new model");
            string part=Path.Combine(dir.FullName,"shard.12345678.partial");
            File.WriteAllBytes(part,new byte[40]);
            Require(ModelDownload.Measure(dir.FullName,release).ToDownload==60,"resume the pinned revision");
            File.WriteAllBytes(part,new byte[120]);
            var restarted=ModelDownload.Measure(dir.FullName,release);
            Require(restarted.ToDownload==100 && restarted.AdditionalBytes==0,"oversized partial reuses space");
            File.WriteAllBytes(Path.Combine(dir.FullName,"shard"),new byte[100]);
            Require(ModelDownload.Measure(dir.FullName,release).ToDownload==0,"existing model needs verification only");
            var huge=new Release {revision="1234567890",files=new[]{new WeightFile{name="huge",size=Int64.MaxValue/4}}};
            try {
                ModelDownload.Run(dir.FullName,huge,new Uri("http://127.0.0.1:1/"),new Reporter(),CancellationToken.None).GetAwaiter().GetResult();
                throw new Exception("missing disk preflight");
            }catch(IOException ex){Require(ex.Message.Contains("空间不足"),"storage error before network I/O");}
            Require(!File.Exists(Path.Combine(dir.FullName,"huge.12345678.partial")),"no partial created");
        }finally{dir.Delete(true);}
        var latency=new RecentLatency();
        for(int i=1;i<=21;i++)latency.Add(i);
        Require(latency.Text.Contains("20 步") && latency.Text.Contains("12 ms") && latency.Text.Contains("20 ms"),"rolling mean and P95");
        latency.Clear();Require(latency.Text=="","no stale latency");
        var health=Storage.Json.Deserialize<Dictionary<string,object>>("{\"offload\":{\"streaming\":false,\"wddm_spill_risk\":true}}");
        Require(MachineDiagnostics.EngineWarning(health).Contains("换页"),"engine reports paging risk");
        health=Storage.Json.Deserialize<Dictionary<string,object>>("{\"offload\":{\"streaming\":true,\"wddm_spill_risk\":false}}");
        Require(MachineDiagnostics.EngineWarning(health).Contains("卸载"),"engine reports offload");
        health=Storage.Json.Deserialize<Dictionary<string,object>>("{\"offload\":{\"streaming\":\"false\"}}");
        Require(MachineDiagnostics.EngineWarning(health)=="" && MachineDiagnostics.EngineWarning(null)=="","unsupported engine has no warning");
    }
    [STAThread] public static int Main(string[] a) {
        AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable",true);
        if(a.Length==1 && a[0]=="--child")return Child.Host();
        if(a.Length>0 && a[0]=="--apply-update")return Updates.Apply(a);
        try{
            ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
            switch(a[0]){
            case "frame-samples":CheckPresentSamples();break;
            case "game-fps":
                using(var counter=new GameFrames(Int32.Parse(a[1]))){
                    var timer=Stopwatch.StartNew();double ms=0;bool failed=false;
                    while(ms<=0 && !failed && timer.Elapsed.TotalSeconds<12){Thread.Sleep(100);ms=counter.Read(out failed);}
                    Require(ms>0,"no game presentation sample");
                    Console.WriteLine("Game FPS {0:0.0}, frame interval {1:0.0} ms",1000/ms,ms);
                }
                Thread.Sleep(3000);break;
            case "diagnostics":
                CheckDiagnostics();break;
            case "probe-machine":
                var machine=MachineDiagnostics.Read(a[1],a[2]);
                Console.WriteLine(machine.Summary+"\n"+machine.Details);
                Console.WriteLine(GpuDevice.Read().MemoryText);break;
            case "official":
                var r=Release.Official();var selected=r.files.First(item=>item.name=="config.json");
                var progress=new Reporter();
                ModelDownload.Run(a[1],new Release{revision=r.revision,files=new[]{selected}},
                    new Uri("https://huggingface.co/"+r.repo+"/resolve/"+r.revision+"/"),progress,CancellationToken.None).GetAwaiter().GetResult();
                Require(progress.Done==selected.size,"wrong number of bytes");break;
            case "weights":
                ModelDownload.Download(a[1],new Reporter(),CancellationToken.None).GetAwaiter().GetResult();break;
            case "large-probe":
                var catalog=Release.Official();
                var shard=catalog.files.First(item=>item.name.EndsWith(".safetensors",StringComparison.Ordinal));
                var cancel=new CancellationTokenSource();var observe=new Reporter{Stop=cancel};
                try {ModelDownload.Run(a[1],new Release{revision=catalog.revision,files=new[]{shard}},
                    new Uri("https://huggingface.co/"+catalog.repo+"/resolve/"+catalog.revision+"/"),observe,cancel.Token).GetAwaiter().GetResult();}
                catch(OperationCanceledException){}
                Require(cancel.IsCancellationRequested && observe.Done>=20*1024*1024,"large transfer did not cross a range boundary");break;
            case "pinyin":
                var ime=new Pinyin();
                foreach(char c in "tingzhi")ime.Add(c);
                Require(ime.Preview().Contains("停止")&&ime.Select(0)=="停止"&&ime.Letters=="","phrase selection");
                foreach(char c in "shi")ime.Add(c);
                string first=ime.Preview();ime.Next(1);Require(ime.Preview()!=first,"paging");
                ime.Back();Require(ime.Letters=="sh","backspace");ime.Clear();break;
            case "updates":
                ServicesChecks.Update(a[1],a[2],a[3]);break;
            case "handoff":
                Updates.Handoff(new AvailableUpdate{Version=new Version(1,0,1,0),Digest=a[1],File=Path.Combine(Storage.Data,"update","launcher.next")},true);break;
            case "events":
                ServicesChecks.Events(a[1]);break;
            case "online-screen":
                ServicesChecks.OnlineScreen();break;
            case "transfer":
                var f=new WeightFile{name="fixture.bin",size=Int64.Parse(a[3]),sha256=a[4]};
                var token=new CancellationTokenSource();if(a.Length>5)token.CancelAfter(Int32.Parse(a[5]));
                ModelDownload.Run(a[1],new Release{revision="12345678",files=new[]{f}},new Uri(a[2]),new Reporter(),token.Token,a.Length>6?Int32.Parse(a[6]):60000).GetAwaiter().GetResult();break;
            case "render":
                Render(a[1]);break;
            case "hud-fixture":
                Desktop.SetProcessDpiAwarenessContext(new IntPtr(-4));
                HudFixture(new IntPtr(Int64.Parse(a[1])));break;
            case "hud-window":
                var overlay=new Hud(s=>{},()=>{});
                var hwnd=new System.Windows.Interop.WindowInteropHelper(overlay).EnsureHandle();
                uint affinity;int style=Desktop.GetWindowLong(hwnd,-20);
                Require(GetWindowDisplayAffinity(hwnd,out affinity) && affinity==0x11,"HUD capture exclusion");
                Require((style&0x080000A0)==0x080000A0,"HUD no-activate, tool-window and click-through styles");
                overlay.Close();break;
            case "child-job":
                CheckChild();break;
            case "job-fixture":
                Require(a[1]=="荧 \"test\"\\","Windows argument escaping");
                Console.InputEncoding=new UTF8Encoding(false);
                var received=Storage.Json.Deserialize<Dictionary<string,string>>(Console.ReadLine());
                Require(received["goal"]=="向左前进","UTF-8 input pipe");
                using(var leaf=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"job-idle"){UseShellExecute=false,CreateNoWindow=true})){
                    Console.WriteLine(leaf.Id);Console.Out.Flush();leaf.WaitForExit();
                }
                break;
            case "job-idle":
                Thread.Sleep(30000);break;
            default:throw new ArgumentException("unknown check");
            }
            Console.WriteLine("PASS "+a[0]);return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex.ToString());return 1;}
    }
    static void Require(bool ok,string why){if(!ok)throw new Exception(why);}
    [DllImport("user32",SetLastError=true)] static extern bool GetWindowDisplayAffinity(IntPtr hwnd,out uint affinity);
    static void CheckChild(){
        var announced=new TaskCompletionSource<int>();
        using(var child=new Child(Assembly.GetExecutingAssembly().Location,"job-fixture "+Child.Quote("荧 \"test\"\\"),
                Storage.Base,s=>{int n;if(Int32.TryParse(s,out n))announced.TrySetResult(n);},s=>Console.Error.WriteLine(s))){
            Require(child.Send(new{goal="向左前进"}),"child handshake");
            Require(announced.Task.Wait(5000),"no descendant appeared");
            using(var leaf=Process.GetProcessById(announced.Task.Result)){
                child.Kill();
                Require(child.Completion.Wait(5000) && leaf.WaitForExit(5000),"job did not terminate descendants");
            }
        }
    }
    static void HudFixture(IntPtr target){
        Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        Action<object> publish=o=>{Console.WriteLine(Storage.Json.Serialize(o));Console.Out.Flush();};
        var hud=new Hud(s=>publish(new{kind="goal",text=s}),()=>publish(new{kind="stop"}));
        app.MainWindow=hud;hud.Attach(target);hud.Show();
        publish(new{kind="shown",hwnd=new System.Windows.Interop.WindowInteropHelper(hud).Handle.ToInt64()});
        var hook=typeof(Hud).GetMethod("KeyHook",BindingFlags.NonPublic|BindingFlags.Instance);
        Task.Run(delegate{
            string line;
            while((line=Console.ReadLine())!=null){
                var cmd=Storage.Json.Deserialize<Dictionary<string,object>>(line);
                hud.Dispatcher.Invoke(new Action(delegate{
                    string kind=(string)cmd["cmd"];
                    if(kind=="compose"){hud.ToggleCompose();publish(new{kind="editing",on=hud.IsComposing});}
                    if(kind=="stage")hud.Stage((string)cmd["value"]);
                    if(kind=="result")hud.Result((string)cmd["thought"],(string)cmd["action"],Convert.ToInt32(cmd["ms"]));
                    if(kind=="keys"){
                        // Deliver test events to our own hook callback only. There
                        // is no physical keyboard or desktop-level keyboard replay.
                        var buffer=Marshal.AllocHGlobal(32);
                        try {
                            foreach(char c in (string)cmd["value"]){
                                int key=c=='\n'?13:Char.ToUpperInvariant(c);
                                for(int i=0;i<32;i++)Marshal.WriteByte(buffer,i,0);
                                Marshal.WriteInt32(buffer,key);
                                hook.Invoke(hud,new object[]{0,new IntPtr(0x100),buffer});
                                // Enter ends capture; do not send its release to an unhooked handler.
                                if(hud.IsComposing){Marshal.WriteInt32(buffer,8,128);hook.Invoke(hud,new object[]{0,new IntPtr(0x101),buffer});}
                            }
                        }finally{Marshal.FreeHGlobal(buffer);}
                    }
                    if(kind=="close")hud.Close();
                }));
                if((string)cmd["cmd"]=="close")return;
            }
            hud.Dispatcher.BeginInvoke(new Action(hud.Close));
        });
        app.Run();
    }
    static void Render(string dir){
        System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        Window w;using(var stream=Storage.Resource("Main.xaml")) w=(Window)XamlReader.Load(stream);
        var services=Services.Embedded();
        var owner=new Launcher(w,Settings.Load(),services,new Telemetry(services,false));
        ((TextBox)w.FindName("RuntimePath")).Text=@"D:\Games\Lumine2";
        ((TextBox)w.FindName("ModelPath")).Text=@"D:\Models\Lumine2";
        var panel=(FrameworkElement)w.Content;
        var container=(Grid)panel;
        // Inherit the real window's fonts, theme and resource lookups.
        w.Content=null;foreach(var k in w.Resources.Keys)container.Resources[k]=w.Resources[k];
        container.SetValue(TextBlock.FontFamilyProperty,w.FontFamily);container.SetValue(TextBlock.FontSizeProperty,w.FontSize);
        container.SetValue(TextBlock.ForegroundProperty,w.Foreground);
        container.Background=w.Background;container.Visibility=Visibility.Visible;
        var host=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Lumine render test"){Width=1044,Height=740,WindowStyle=0x00800000});
        host.RootVisual=container;
        Directory.CreateDirectory(dir);
        foreach(var size in new[]{new Size(1064,650),new Size(924,580),new Size(900,580),new Size(834,550)}) {
            foreach(var page in new[]{"Console","Library","History"}){
                ((Button)w.FindName("Nav"+page)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                container.Measure(size);container.Arrange(new Rect(size));container.UpdateLayout();
                container.Dispatcher.Invoke(new Action(delegate{}),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var menu=(FrameworkElement)w.FindName("Sidebar");
                var pageHost=(Grid)w.FindName("PageHost");
                Require(menu.TranslatePoint(new Point(),container).X==0 && pageHost.TranslatePoint(new Point(),container).X>=menu.ActualWidth,"sidebar and page must occupy separate columns");
                foreach(var entry in new[]{"Console","Library","History"}){
                    var nav=(Button)w.FindName("Nav"+entry);
                    Require((String)nav.Tag==(entry==page?"active":null),"wrong active menu");
                    Require(((FrameworkElement)w.FindName(entry+"Page")).Visibility==(entry==page?Visibility.Visible:Visibility.Collapsed),"wrong active page");
                }
                Require(Grid.GetRow((StackPanel)w.FindName("LivePanel"))==(pageHost.ActualWidth<740?1:0),"console columns at this width");
                var bmp=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
                bmp.Render(container);var pixels=new byte[bmp.PixelWidth*bmp.PixelHeight*4];bmp.CopyPixels(pixels,bmp.PixelWidth*4,0);
                Require(pixels.Where((b,i)=>i%4==3 && b>0).Count()>bmp.PixelWidth*bmp.PixelHeight/2,"Empty WPF render: "+page);
                if(page=="Library"){
                    foreach(var id in new[]{"RuntimePath","ModelPath"}){
                        var box=(TextBox)w.FindName(id);
                        var edge=box.TranslatePoint(new Point(),container);
                        int lines=0;
                        for(int y=(int)edge.Y+3;y<(int)(edge.Y+box.ActualHeight)-3;y++){
                            int ink=0;
                            for(int x=(int)edge.X+6;x<(int)(edge.X+box.ActualWidth)-4;x++){
                                int i=4*(y*bmp.PixelWidth+x);
                                if(pixels[i]<110 && pixels[i+1]<110 && pixels[i+2]<110)ink++;
                            }
                            if(ink>=3)lines++;
                        }
                        Require(lines>=9,"Clipped text in "+id+" at width "+size.Width);
                    }
                }
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
                using(var file=File.Create(Path.Combine(dir,page+"-"+(int)size.Width+".png")))encoder.Save(file);
            }
        }
        var receive=typeof(Launcher).GetMethod("WorkerEvent",BindingFlags.NonPublic|BindingFlags.Instance);
        receive.Invoke(owner,new object[]{"{\"event\":\"applied\",\"version\":2,\"goal\":\"test\"}"});
        foreach(int version in new[]{2,1}){
            var message=new { @event="result",version=version,thought="",action="W",ms=version==2?125:999 };
            receive.Invoke(owner,new object[]{Storage.Json.Serialize(message)});
        }
        var latency=(TextBlock)w.FindName("LiveLatency");
        Require(latency.Text.Contains("1 步") && latency.Text.Contains("125 ms") && !latency.Text.Contains("999"),"accepted result updates UI, old goal excluded");
        host.Dispose();GC.KeepAlive(owner);
    }
}
}

