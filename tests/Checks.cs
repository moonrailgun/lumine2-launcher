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
            case "hud-input":
                var inputHud=new Hud(s=>{},(editing,request)=>{});
                var box=(TextBox)typeof(Hud).GetField("nativeInput",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(inputHud);
                Require(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(box) && box.AcceptsReturn && box.MaxLength==2048,"system IME and multi-line input");
                Require(((SolidColorBrush)inputHud.Background).Color.A<=110 && ((SolidColorBrush)box.Background).Color.A<255,"translucent passive HUD and editor surfaces");
                inputHud.Close();break;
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
                var overlay=new Hud(s=>{},(editing,request)=>{});
                var hwnd=new System.Windows.Interop.WindowInteropHelper(overlay).EnsureHandle();
                uint affinity;int style=Desktop.GetWindowLong(hwnd,-20);
                Require(GetWindowDisplayAffinity(hwnd,out affinity) && affinity==0x11,"HUD capture exclusion");
                Require((style&0x080000A0)==0x080000A0,"HUD no-activate, tool-window and click-through styles");
                overlay.Close();break;
            case "hud-f8":
                CheckOverlayShortcut();break;
            case "hud-ime":
                CheckOverlayShortcut(true);break;
            case "record-window":
                RecordWindow(a[1],a[2],Int32.Parse(a[3]),Int32.Parse(a[4]));break;
            case "record-background":
                var captureTarget=new Target{Handle=new IntPtr(Int64.Parse(a[1])),Pid=Int32.Parse(a[2])};
                Desktop.SetProcessDpiAwarenessContext(new IntPtr(-4));
                var hiddenHud=new Hud(s=>{},(edit,request)=>{});
                if(a.Length>4 && a[4]=="session"){
                    hiddenHud.Attach(captureTarget.Handle);
                    hiddenHud.Stage("录像验收 · 手动接管");
                    hiddenHud.Result("已暂停，等待玩家继续。","等待",73);
                }
                using(var clip=Recordings.Start(captureTarget,30,0,a[3])){
                    var seconds=Stopwatch.StartNew();
                    while(seconds.Elapsed.TotalSeconds<5 && !clip.Completion.IsCompleted){
                        clip.UpdateOverlay(hiddenHud);
                        Thread.Sleep(200);
                    }
                    clip.Stop();Require(clip.Completion.Wait(10000) && clip.Completion.Result==null,"background recording failed");
                }
                hiddenHud.Close();break;
            case "record-flow":
                RecordingFlow(new IntPtr(Int64.Parse(a[1])),Int32.Parse(a[2]),a[3]);break;
            case "record-settings":
                CheckRecordingMigration();break;
            case "takeover-shortcut":
                CheckTakeoverShortcut();break;
            case "echo-controls":
                string command;
                while((command=Console.ReadLine())!=null){Console.WriteLine(command);Console.Out.Flush();}
                break;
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
    [DllImport("user32")] static extern IntPtr SendMessage(IntPtr hwnd,uint message,IntPtr w,IntPtr l);
    static void CheckTakeoverShortcut(){
        Window w;using(var stream=Storage.Resource("Main.xaml"))w=(Window)XamlReader.Load(stream);
        var services=Services.Embedded();
        var owner=new Launcher(w,Settings.Load(),services,new Telemetry(services,false));
        var hwnd=new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
        var flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var type=typeof(Launcher);
        var worker=type.GetField("worker",flags);
        var commands=new System.Collections.Concurrent.BlockingCollection<string>();
        using(var child=new Child(Assembly.GetExecutingAssembly().Location,"echo-controls",Storage.Base,commands.Add,null)){
            worker.SetValue(owner,child);
            try{
                type.GetMethod("RegisterSessionHotkeys",flags).Invoke(owner,null);
                Require(!Desktop.RegisterHotKey(hwnd,92,2,0x7A),"session owns Ctrl+F11");
                Action chord=()=>SendMessage(hwnd,0x312,new IntPtr(3),new IntPtr(0x7A0002));
                foreach(bool paused in new[]{true,false}){
                    chord();
                    string line;
                    Require(commands.TryTake(out line,2000),"shortcut did not reach worker");
                    var sent=Storage.Json.Deserialize<Dictionary<string,object>>(line);
                    Require((string)sent["cmd"]=="pause" && (bool)sent["active"]==paused,"shortcut toggles manual takeover");
                    Require((string)((Button)w.FindName("PauseGame")).Content==(paused?"继续运行":"暂停接管"),"console shows next action");
                    if(paused){
                        type.GetMethod("WorkerEvent",flags).Invoke(owner,new object[]{"{\"event\":\"paused\",\"version\":1}"});
                        Require(((TextBlock)w.FindName("LiveStage")).Text.Contains("手动接管"),"confirmation after worker releases inputs");
                    }
                }
            }finally{
                worker.SetValue(owner,null);
                type.GetMethod("ReleaseSessionHotkeys",flags).Invoke(owner,null);
            }
            Require(Desktop.RegisterHotKey(hwnd,92,2,0x7A),"Ctrl+F11 available after session");
            Desktop.UnregisterHotKey(hwnd,92);
        }
        w.Close();
    }
    static void CheckRecordingMigration(){
        string file=Path.Combine(Storage.Data,"settings.json");
        Require(!File.Exists(file),"run this check in an empty portable directory");
        Directory.CreateDirectory(Storage.Data);
        try{
            File.WriteAllText(file,"{\"recordingMbps\":16,\"recordingFps\":60,\"usageStatistics\":false}");
            var migrated=Settings.Load();
            Require(migrated.recordingMbps==0 && migrated.recordingFps==30 && !migrated.autoRecord && migrated.usageStatistics==false,"migrate old defaults");
            migrated.recordingMbps=16;migrated.recordingFps=60;migrated.Save();
            var explicitRate=Settings.Load();
            Require(explicitRate.recordingMbps==16 && explicitRate.recordingFps==60,"keep explicit fixed rate after restart");
            File.WriteAllText(file,"{\"recordingMbps\":8,\"recordingFps\":60,\"autoRecord\":true}");
            var custom=Settings.Load();
            Require(custom.recordingMbps==8 && custom.recordingFps==60 && custom.autoRecord,"keep custom legacy settings");
        }finally{File.Delete(file);}
    }
    static void RecordingFlow(IntPtr target,int port,string runtime){
        Desktop.SetProcessDpiAwarenessContext(new IntPtr(-4));
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        Window w;using(var stream=Storage.Resource("Main.xaml"))w=(Window)XamlReader.Load(stream);
        var settings=Settings.Load();settings.runtime=runtime;settings.showGameFps=settings.showFrameTime=false;
        var services=Services.Embedded();var owner=new Launcher(w,settings,services,new Telemetry(services,false));
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        typeof(Launcher).GetField("port",flags).SetValue(owner,port);
        typeof(Launcher).GetField("ready",flags).SetValue(owner,true);
        Action<string> click=id=>((Button)w.FindName(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Func<string> status=()=>((TextBlock)w.FindName("RecordingState")).Text;
        w.Show();click("NavSettings");((CheckBox)w.FindName("AutoRecord")).IsChecked=true;
        var quality=(ComboBox)w.FindName("RecordingBitrate");
        var fps=(ComboBox)w.FindName("RecordingFps");
        Require((int)quality.SelectedValue==0 && (int)fps.SelectedItem==30,"default OBS recording profile");
        click("NavConsole");click("RefreshWindows");var windowList=(ComboBox)w.FindName("TargetWindow");
        windowList.SelectedItem=windowList.Items.Cast<Target>().Single(t=>t.Handle==target);
        click("RunGame");
        var pump=new System.Windows.Threading.DispatcherFrame();var clock=Stopwatch.StartNew();
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(200)};
        int phase=0;string error=null;
        timer.Tick+=delegate{
            if(status().StartsWith("录制失败") || clock.Elapsed.TotalSeconds>35){
                error=status()+" / "+((TextBlock)w.FindName("LiveStage")).Text;pump.Continue=false;return;
            }
            if(phase==0 && clock.Elapsed.TotalSeconds>7 && status().StartsWith("录制中")){phase++;click("StopGame");}
            if(phase==1 && status()=="录像已保存"){
                phase++;quality.SelectedValue=16;fps.SelectedItem=60;click("RecordGame");
            }
            if(phase==2 && clock.Elapsed.TotalSeconds>12 && status().StartsWith("录制中")){
                phase++;w.Close(); // Close must await MP4 finalization.
            }
        };
        w.Closed+=delegate{pump.Continue=false;};
        try{timer.Start();System.Windows.Threading.Dispatcher.PushFrame(pump);}
        finally{timer.Stop();if(w.IsVisible)w.Close();}
        Require(error==null && phase==3,"auto start/stop or manual recording on close failed: "+error);
    }
    static void RecordWindow(string path,string wav,int fps,int mbps){
        Desktop.SetProcessDpiAwarenessContext(new IntPtr(-4));
        var game=new Window{Title="Recording test arena",Width=960,Height=540,Background=Brushes.Teal};
        var marker=new TextBlock{Text="Recording test arena",FontSize=30,Margin=new Thickness(30),Foreground=Brushes.White};
        game.Content=marker;game.Show();game.Activate();
        var window=new System.Windows.Interop.WindowInteropHelper(game).Handle;
        var hud=new Hud(s=>{},(edit,request)=>{});hud.Attach(window);hud.Stage("录像测试");hud.Show();
        using(var sound=new System.Media.SoundPlayer(wav))
        using(var session=Recordings.Start(new Target{Pid=Process.GetCurrentProcess().Id,Handle=window},fps,mbps,path)){
            var clock=Stopwatch.StartNew();var frame=new System.Windows.Threading.DispatcherFrame();
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            sound.PlayLooping();
            timer.Tick+=delegate{
                double seconds=clock.Elapsed.TotalSeconds;
                marker.Margin=new Thickness(20+(seconds*65)%250,30,0,0);
                hud.Stage(seconds<3?"录像测试":"文字已经发生变化");session.UpdateOverlay(hud);
                if(seconds>5)hud.Hide();
                if(seconds>7)session.Stop();
                if(session.Completion.IsCompleted || seconds>24)frame.Continue=false;
            };
            try{timer.Start();System.Windows.Threading.Dispatcher.PushFrame(frame);}
            finally{timer.Stop();sound.Stop();hud.Close();game.Close();}
            Require(session.Completion.IsCompleted,"recording did not complete");
            Require(session.Completion.Result==null,"recorder: "+session.Completion.Result);
        }
    }
    [DllImport("user32",SetLastError=true)] static extern bool GetWindowDisplayAffinity(IntPtr hwnd,out uint affinity);
    [DllImport("user32")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    static byte SurfaceAlpha(Window window){
        window.UpdateLayout();
        var bitmap=new RenderTargetBitmap(16,16,96,96,PixelFormats.Pbgra32);
        bitmap.Render(window);
        var pixel=new byte[4];bitmap.CopyPixels(new Int32Rect(6,6,1,1),pixel,4,0);
        return pixel[3];
    }
    static void CheckOverlayShortcut(bool checkInstalledIme=false){
        var game=new Window{Title="Launcher shortcut test",Width=900,Height=600};
        var other=new Window{Title="Launcher focus test",Width=200,Height=100};
        string submitted=null;
        Hud hud=null;
        hud=new Hud(s=>submitted=s,(editing,request)=>{if(editing)hud.InputsReleased(request);});
        var hook=typeof(Hud).GetMethod("KeyHook",BindingFlags.NonPublic|BindingFlags.Instance);
        var packet=Marshal.AllocHGlobal(32);
        try {
            for(int i=0;i<32;i++)Marshal.WriteByte(packet,i,0);
            Action<int,int> key=delegate(int vk,int flags){
                Marshal.WriteInt32(packet,0,vk);Marshal.WriteInt32(packet,8,flags);
                hook.Invoke(hud,new object[]{0,new IntPtr((flags&128)!=0?0x101:0x100),packet});
            };
            game.Show();game.Activate();
            var target=new System.Windows.Interop.WindowInteropHelper(game).Handle;
            Require(Desktop.GetForegroundWindow()==target,"test window needs focus");
            hud.Attach(target);hud.Show();
            var passiveAlpha=SurfaceAlpha(hud);
            Require(hud.AllowsTransparency && passiveAlpha>=80 && passiveAlpha<=100,"passive HUD pixel alpha: "+passiveAlpha);
            key(0x77,16);key(0x77,144);
            Require(!hud.IsComposing,"model-generated F8 leaves HUD closed");
            key(0x77,0);Require(hud.IsComposing,"F8 opens the editor");
            var input=System.Windows.Input.Keyboard.FocusedElement as TextBox;
            Require(input!=null && System.Windows.Input.InputMethod.GetIsInputMethodEnabled(input),"F8 focuses a Windows IME text box");
            Require(hud.Width>=640 && input.ActualHeight>=70,"editor fits a multi-line goal");
            var editingAlpha=SurfaceAlpha(hud);
            Require(editingAlpha>=175 && editingAlpha<=198,"editor background pixel alpha: "+editingAlpha);
            uint exclusion;
            Require(GetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(hud).Handle,out exclusion) && exclusion==0x11,"editor excluded from game capture");
            key(0x77,0);key(0x77,128);Require(hud.IsComposing,"holding F8 opens only once");
            if(checkInstalledIme){
                // This interactive check uses the installed Chinese IME in our own test window.
                var language=System.Windows.Input.InputLanguageManager.Current;
                var before=language.CurrentInputLanguage;
                try {
                    language.CurrentInputLanguage=System.Globalization.CultureInfo.GetCultureInfo("zh-CN");
                    var editorHandle=new System.Windows.Interop.WindowInteropHelper(hud).Handle;
                    var keys=new byte[]{0x4e,0x49,0x48,0x41,0x4f,0x20,0x0d,0x0d};
                    int index=0;bool lostFocus=false;
                    var pump=new System.Windows.Threading.DispatcherFrame();
                    var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(210)};
                    timer.Tick+=delegate{
                        if(submitted!=null || index==keys.Length){pump.Continue=false;return;}
                        if(Desktop.GetForegroundWindow()!=editorHandle || !input.IsKeyboardFocused){lostFocus=true;pump.Continue=false;return;}
                        byte vk=keys[index++];
                        keybd_event(vk,0,0,UIntPtr.Zero);keybd_event(vk,0,2,UIntPtr.Zero);
                    };
                    timer.Start();
                    try{System.Windows.Threading.Dispatcher.PushFrame(pump);}finally{timer.Stop();}
                    Require(!lostFocus,"input is addressed to the test editor");
                    Require(submitted!=null && System.Text.RegularExpressions.Regex.IsMatch(submitted,@"[\u4e00-\u9fff]"),
                        "system IME commit: submitted="+submitted+" text="+input.Text+" editing="+hud.IsComposing+" lang="+language.CurrentInputLanguage);
                    Console.WriteLine("IME committed: "+submitted);
                    return;
                }finally{language.CurrentInputLanguage=before;}
            }
            input.Text="丢弃这个草稿";
            key(0x77,0);key(0x77,128);Require(!hud.IsComposing && submitted==null,"F8 cancels an unsent draft");
            other.Show();other.Activate();
            Require(Desktop.GetForegroundWindow()==new System.Windows.Interop.WindowInteropHelper(other).Handle,"second test window needs focus");
            key(0x77,0);key(0x77,128);Require(!hud.IsComposing,"F8 outside the game leaves HUD closed");
            game.Activate();
            key(0x77,0);key(0x77,128);
            input=(TextBox)System.Windows.Input.Keyboard.FocusedElement;
            input.SelectedText="向左，寻找宝箱";
            var enter=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(input),0,System.Windows.Input.Key.Return);
            enter.RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent;
            input.RaiseEvent(enter);
            hud.Dispatcher.Invoke(new Action(delegate{}),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Require(!hud.IsComposing && submitted=="向左，寻找宝箱","Enter submits the committed Unicode goal");
            Require(Desktop.GetForegroundWindow()==target,"sending returns focus to the game");
        } finally {hud.Close();other.Close();game.Close();Marshal.FreeHGlobal(packet);}
    }
    static void CheckChild(){
        var previous=Console.InputEncoding;
        try {
            foreach(bool emitBom in new[]{false,true}){
                Console.InputEncoding=new UTF8Encoding(emitBom);
                CheckChildPipeAndJob();
            }
        } finally {Console.InputEncoding=previous;}
    }
    static void CheckChildPipeAndJob(){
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
        var hud=new Hud(s=>publish(new{kind="goal",text=s}),(editing,request)=>publish(new{kind="editorFocus",active=editing,request=request}));
        app.MainWindow=hud;hud.Attach(target);hud.Show();
        publish(new{kind="shown",hwnd=new System.Windows.Interop.WindowInteropHelper(hud).Handle.ToInt64()});
        Task.Run(delegate{
            string line;
            while((line=Console.ReadLine())!=null){
                var cmd=Storage.Json.Deserialize<Dictionary<string,object>>(line);
                hud.Dispatcher.Invoke(new Action(delegate{
                    string kind=(string)cmd["cmd"];
                    if(kind=="compose")hud.ToggleCompose();
                    if(kind=="released"){hud.InputsReleased(Convert.ToInt32(cmd["request"]));publish(new{kind="editing",on=hud.IsComposing});}
                    if(kind=="stage")hud.Stage((string)cmd["value"]);
                    if(kind=="result")hud.Result((string)cmd["thought"],(string)cmd["action"],Convert.ToInt32(cmd["ms"]));
                    if(kind=="text" || kind=="enter"){
                        var input=System.Windows.Input.Keyboard.FocusedElement as TextBox;
                        if(!hud.IsComposing || input==null){publish(new{kind="error",detail="native HUD textbox did not receive focus",composing=hud.IsComposing,focus=Convert.ToString(System.Windows.Input.Keyboard.FocusedElement)});return;}
                        if(kind=="text"){input.SelectedText=(string)cmd["value"];publish(new{kind="draft",value=input.Text});}
                        else{
                            if(Desktop.GetForegroundWindow()!=new System.Windows.Interop.WindowInteropHelper(hud).Handle){publish(new{kind="error",detail="fixture lacks foreground"});return;}
                            keybd_event(0x0d,0,0,UIntPtr.Zero);keybd_event(0x0d,0,2,UIntPtr.Zero);
                        }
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
        var warning=w.FindName("RunModelWarning") as TextBlock;
        Require(warning!=null && warning.Visibility==Visibility.Visible && warning.Text.Contains("加载模型"),"show how to load the model beside the disabled run controls");
        var warningColor=((SolidColorBrush)warning.Foreground).Color;
        Require(warningColor.R>warningColor.G*2 && warningColor.R>warningColor.B*2,"model warning must be red");
        var ready=typeof(Launcher).GetField("ready",BindingFlags.NonPublic|BindingFlags.Instance);
        var refresh=typeof(Launcher).GetMethod("Refresh",BindingFlags.NonPublic|BindingFlags.Instance);
        ready.SetValue(owner,true);refresh.Invoke(owner,null);
        Require(warning.Visibility==Visibility.Collapsed && ((Button)w.FindName("RunGame")).IsEnabled,"hide the warning when the model is ready");
        ready.SetValue(owner,false);refresh.Invoke(owner,null);
        Require(warning.Visibility==Visibility.Visible && !((Button)w.FindName("RunGame")).IsEnabled,"restore the warning after unloading");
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
            foreach(var page in new[]{"Console","Library","History","Settings"}){
                ((Button)w.FindName("Nav"+page)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                container.Measure(size);container.Arrange(new Rect(size));container.UpdateLayout();
                container.Dispatcher.Invoke(new Action(delegate{}),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var menu=(FrameworkElement)w.FindName("Sidebar");
                var pageHost=(Grid)w.FindName("PageHost");
                Require(menu.TranslatePoint(new Point(),container).X==0 && pageHost.TranslatePoint(new Point(),container).X>=menu.ActualWidth,"sidebar and page must occupy separate columns");
                foreach(var entry in new[]{"Console","Library","History","Settings"}){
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

