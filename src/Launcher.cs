using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Lumine {
internal sealed class Preset {
    public string Id,Label,Exe;
    public Preset(string id,string label,string exe){Id=id;Label=label;Exe=exe;}
    public override string ToString(){return Label;}
}
internal sealed partial class Launcher {
    readonly Window main;
    readonly Settings settings;
    readonly ListBox trace;
    readonly Hud hud;
    readonly Telemetry telemetry;
    readonly Updates updates;
    readonly DispatcherTimer performanceTimer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(5)};
    readonly RecentLatency latency=new RecentLatency();
    int machineRevision;
    bool checkingMachine,readingPerformance,engineReportsOffload;
    CancellationTokenSource updateCheck;
    AvailableUpdate pendingUpdate;
    bool servicesStarted,restartForUpdate,sessionStarted;
    string activePage;
    Window preview;
    bool haveFrame;
    static readonly HttpClient local=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(3)};
    Child server,worker,installer;
    int port;
    bool ready,closing,stopPending,unloading;
    bool manuallyPaused;
    int pauseVersion;
    string serverLog,sessionFolder;
    static string NewLogId(){return DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss")+"_"+Guid.NewGuid().ToString("N").Substring(0,8);}
    readonly string launcherLog=Path.Combine("logs","launcher",NewLogId()+".jsonl");
    bool launcherLogFailed;
    CancellationTokenSource transfer;
    IntPtr hwnd;
    string serverTail="",workerTail="";
    int lastVersion,desiredVersion;
    readonly Preset[] presets={
        new Preset("genshin_impact_cn","原神 · 中文","YuanShen.exe"),
        new Preset("genshin_impact_en","Genshin Impact · English","GenshinImpact.exe"),
        new Preset("cyberpunk_2077_cn","赛博朋克 2077 · 中文","Cyberpunk2077.exe"),
        new Preset("cyberpunk_2077_en","Cyberpunk 2077 · English","Cyberpunk2077.exe"),
        new Preset("spider_man_2_cn","漫威蜘蛛侠 2 · 中文","Spider-Man2.exe"),
        new Preset("spider_man_2_en","Marvel’s Spider-Man 2 · English","Spider-Man2.exe"),
        new Preset("custom","自定义窗口与提示词",null)
    };
    T Get<T>(string name) where T:FrameworkElement {
        var item=main.FindName(name) as T;
        if(item==null)throw new InvalidOperationException("Missing UI element: "+name);
        return item;
    }
    TextBox Box(string id){return Get<TextBox>(id);}
    Button Btn(string id){return Get<Button>(id);}
    void Text(string name,string value){Get<TextBlock>(name).Text=value;}
    void Ui(Action fn){if(!closing && !main.Dispatcher.HasShutdownStarted)main.Dispatcher.BeginInvoke(new Action(delegate{if(!closing)fn();}));}
    void Click(string name,Action action){Btn(name).Click+=delegate{try{action();}catch(Exception ex){Fail(ex.Message);}};}
    void Status(string state){Text("StatusText",state);Text("HeroStatus",state);}
    void Trace(string msg) {
        if(!launcherLogFailed){
            try{
                var path=Path.Combine(Storage.Data,launcherLog);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path,Storage.Json.Serialize(new{time=DateTime.UtcNow.ToString("o"),message=msg})+"\n",new System.Text.UTF8Encoding(false));
            }catch(IOException){launcherLogFailed=true;}catch(UnauthorizedAccessException){launcherLogFailed=true;}
            if(launcherLogFailed)trace.Items.Insert(0,"启动器日志写入失败，请检查磁盘空间和目录权限。");
        }
        Get<TextBlock>("EmptyHistory").Visibility=Visibility.Collapsed;
        trace.Items.Insert(0,DateTime.Now.ToString("HH:mm:ss")+"     "+msg);
        while(trace.Items.Count>220)trace.Items.RemoveAt(trace.Items.Count-1);
    }
    void Fail(string s){Trace("错误 · "+s);Text("LiveStage",s);Status(s);Text("DownloadStatus",s);}
    public Launcher(Window window,Settings preferences,Services services,Telemetry tracking) {
        main=window;settings=preferences;trace=Get<ListBox>("TraceList");
        telemetry=tracking;
        updates=new Updates(services.repository,Path.Combine(Storage.Data,"update"),tracking:tracking);
        var usage=Get<CheckBox>("UsageStatistics");
        usage.IsChecked=settings.usageStatistics??true;
        usage.IsEnabled=telemetry.Configured;
        if(!usage.IsEnabled){usage.IsChecked=false;usage.ToolTip="此构建尚未配置 Tianji。";}
        RoutedEventHandler trackingChanged=delegate{
            settings.usageStatistics=usage.IsChecked==true;
            telemetry.SetEnabled(settings.usageStatistics.Value);
            if(settings.usageStatistics.Value){telemetry.Start();telemetry.Screen(activePage);}
            settings.Save();
        };
        usage.Checked+=trackingChanged;usage.Unchecked+=trackingChanged;
        Btn("UpdateButton").Content="v"+Services.VersionText+" · 检查更新";
        Click("UpdateButton",delegate{
            if(pendingUpdate==null){CheckUpdate(true);return;}
            if(server==null && worker==null && installer==null && transfer==null){restartForUpdate=true;main.Close();}
        });
        main.ContentRendered+=delegate{
            if(servicesStarted)return;
            servicesStarted=true;telemetry.Screen(activePage);CheckUpdate(false);CheckMachine();
        };
        main.Activated+=delegate{if(servicesStarted)telemetry.Screen(activePage);};
        Get<Grid>("PageHost").SizeChanged+=delegate(object sender,SizeChangedEventArgs e){ArrangeConsole(e.NewSize.Width);};
        foreach(var pair in new[]{new[]{"BrandMark","lumine-brand.png"},new[]{"HeroArt","lumine-cover.jpg"}}){
            using(var stream=Storage.Resource(pair[1])){
                var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();Get<Image>(pair[0]).Source=bitmap;
            }
        }
        hud=new Hud(SubmitGoal,(editing,request)=>{
            if(worker!=null && !stopPending && worker.Send(new{cmd="editing",active=editing,request=request}))return;
            if(editing)hud.EndCompose();
        });
        var fps=Get<CheckBox>("HudFps");var frameTime=Get<CheckBox>("HudFrameTime");var inference=Get<CheckBox>("HudInference");
        fps.IsChecked=settings.showGameFps;frameTime.IsChecked=settings.showFrameTime;inference.IsChecked=settings.showInferenceMs;
        hud.Configure(settings.showGameFps,settings.showFrameTime,settings.showInferenceMs);
        RoutedEventHandler overlayChanged=delegate{
            settings.showGameFps=fps.IsChecked==true;settings.showFrameTime=frameTime.IsChecked==true;settings.showInferenceMs=inference.IsChecked==true;
            hud.Configure(settings.showGameFps,settings.showFrameTime,settings.showInferenceMs);
            try{settings.Save();}catch(Exception ex){Fail(ex.Message);}
        };
        foreach(var box in new[]{fps,frameTime,inference}){box.Checked+=overlayChanged;box.Unchecked+=overlayChanged;}
        Box("RuntimePath").Text=settings.runtime;Box("ModelPath").Text=settings.model;
        Box("GoalInput").Text=settings.goal;Box("GoalInput").MaxLength=2048;
        var combo=Get<ComboBox>("GamePreset");
        combo.ItemsSource=presets;
        combo.SelectedItem=presets.FirstOrDefault(p=>p.Id==settings.preset)??presets[0];
        combo.SelectionChanged+=delegate {if(worker!=null)return;settings.preset=((Preset)combo.SelectedItem).Id;RefreshWindows(true);UpdatePrompt();};
        foreach(var id in new[]{"RuntimePath","ModelPath"})Box(id).LostKeyboardFocus+=delegate{if(server==null && transfer==null && installer==null){try{Sync();Refresh();}catch(Exception ex){Fail(ex.Message);}}};
        Click("NavConsole",delegate{Nav("Console");});Click("NavLibrary",delegate{Nav("Library");});Click("NavHistory",delegate{Nav("History");});
        Click("NavSettings",delegate{Nav("Settings");});ConfigureRecording();
        Click("OpenModelLog",delegate{
            var dir=Path.Combine(Storage.Data,"logs","sessions");
            var latest=Directory.Exists(dir)?Directory.EnumerateDirectories(dir)
                .OrderByDescending(p=>p,StringComparer.Ordinal)
                .Select(p=>new FileInfo(Path.Combine(p,"model-io.jsonl")))
                .FirstOrDefault(f=>f.Exists && f.Length>0):null;
            if(latest==null){Trace("暂无模型输入输出。开始运行并完成一轮推理后，再到这里查看。");return;}
            Process.Start("explorer.exe","/select,"+Child.Quote(latest.FullName));
        });
        Click("OpenLogs",delegate{
            var dir=Path.Combine(Storage.Data,"logs");Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir){UseShellExecute=true});
        });
        Click("PickRuntime",delegate{Pick("RuntimePath");});Click("PickModel",delegate{Pick("ModelPath");});
        Click("Credits",delegate{
            string notice=String.Join("\n\n",new[]{Storage.ReadResource("credits.txt"),Storage.ReadResource("Lumine-Apache-2.0.txt"),Storage.ReadResource("PresentMon-LICENSE.txt"),Storage.ReadResource("ScreenRecorderLib-LICENSE.txt")});
            var credits=new Window{Title="Lumine 2 Launcher · 来源与许可",Width=660,Height=500,Owner=main,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Content=new TextBox{Text=notice,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(18)}};
            AutomationProperties.SetAutomationId(credits,"CreditsWindow");
            credits.Activated+=delegate{telemetry.Screen("Credits");};
            credits.ShowDialog();
        });
        Click("SetupRuntime",Install);Click("DownloadModel",Download);
        Click("RecheckMachine",delegate{Sync(false);CheckMachine();});
        performanceTimer.Tick+=delegate{ReadPerformance();};
        Click("CancelDownload",delegate{if(transfer!=null)transfer.Cancel();});
        Click("LoadModel",Load);Click("UnloadModel",Unload);
        Click("RunGame",Run);Click("StopGame",StopRun);
        Click("PauseGame",delegate{TogglePause(true);});
        Click("PreviewFrame",delegate{if(worker!=null && haveFrame)worker.Send(new{cmd="preview"});});
        Click("BrowsePrompt",PickPrompt);Click("RefreshWindows",RefreshWindows);
        Click("SendGoal",delegate{SubmitGoal(Box("GoalInput").Text);});
        Box("GoalInput").KeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Enter){SubmitGoal(Box("GoalInput").Text);e.Handled=true;}};
        foreach(var name in new[]{"RuntimePath","ModelPath","GoalInput","GamePreset","TargetWindow","LoadModel","RunGame","StopGame","LiveStage","LiveThought","TraceList","NavLibrary","NavHistory","NavConsole","DownloadModel","SetupRuntime","SendGoal","RefreshWindows","UnloadModel"})
            AutomationProperties.SetAutomationId(Get<FrameworkElement>(name),name);
        main.SourceInitialized+=delegate{
            hwnd=new WindowInteropHelper(main).Handle;Desktop.Decorate(hwnd);
            HwndSource.FromHwnd(hwnd).AddHook(Messages);
        };
        main.StateChanged+=delegate{if(main.WindowState==WindowState.Minimized)telemetry.Flush();else if(ready)ReadPerformance();};
        main.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(recording!=null){e.Cancel=true;closeAfterRecording=true;StopRecording();return;}
            if(pendingUpdate!=null){
                try{Updates.Handoff(pendingUpdate,restartForUpdate);}
                catch(Exception ex){
                    if(restartForUpdate){restartForUpdate=false;e.Cancel=true;Fail("无法应用更新 · "+ex.Message);return;}
                }
            }
            closing=true;
            performanceTimer.Stop();
            if(updateCheck!=null)updateCheck.Cancel();
            if(transfer!=null)transfer.Cancel();
            if(worker!=null)worker.Send(new {cmd="stop"});
            // Normal exit gives the input worker time to run its release block.
            if(worker!=null){try{worker.Completion.Wait(550);}catch{}worker.Dispose();}
            EndTrackedSession();
            if(installer!=null)installer.Dispose();if(server!=null)server.Dispose();
            ReleaseSessionHotkeys();
            hud.Close();
            try{Sync();}catch{}
            telemetry.FlushOnExit();
        };
        UpdatePrompt();RefreshWindows();Refresh();Nav("Console");Status("等待加载模型");
    }
    void ArrangeConsole(double width){
        bool compact=width<740;
        var columns=Get<Grid>("SessionColumns");
        var live=Get<StackPanel>("LivePanel");
        Grid.SetColumnSpan((UIElement)columns.Children[0],compact?3:1);
        Grid.SetColumn(live,compact?0:2);Grid.SetColumnSpan(live,compact?3:1);
        Grid.SetRow(live,compact?1:0);live.Margin=new Thickness(0,compact?24:0,0,0);
        Get<Grid>("Cover").Height=compact?205:232;
    }
    void Nav(string page){
        if(servicesStarted && activePage!=page)telemetry.Screen(page);
        activePage=page;
        foreach(var n in new[]{"Console","Library","History","Settings"}){
            Get<FrameworkElement>(n+"Page").Visibility=n==page?Visibility.Visible:Visibility.Collapsed;
            Btn("Nav"+n).Tag=n==page?"active":null;
        }
        if(page=="Console" && ready)ReadPerformance();
    }
    async void CheckMachine() {
        machineRevision++;
        if(checkingMachine || closing)return;
        checkingMachine=true;
        try {
            int revision;
            do {
                revision=machineRevision;
                string model=settings.model,runtime=settings.runtime;
                Text("MachineState","正在检查设备和目录…");
                MachineDiagnostics report;
                try{report=await Task.Run(()=>MachineDiagnostics.Read(model,runtime));}
                catch(Exception ex){report=new MachineDiagnostics {Summary="无法完成环境自检",Details="请检查目录后重新检测。"+ex.Message,NeedsAttention=true};}
                if(closing)return;
                if(revision==machineRevision){
                    Text("MachineState","环境自检 · "+report.Summary);Text("MachineReadings",report.Details);
                    if(report.NeedsAttention)Get<Expander>("MachineDetails").IsExpanded=true;
                }
            }while(revision!=machineRevision);
        }finally{checkingMachine=false;}
    }
    async void ReadPerformance() {
        bool visible=activePage=="Console" && main.WindowState!=WindowState.Minimized;
        if(readingPerformance || closing || !ready || unloading || (!visible && worker==null))return;
        var owner=server;
        int samplePort=port;
        bool withHealth=engineReportsOffload;
        readingPerformance=true;
        try {
            string memory=(await Task.Run(()=>GpuDevice.Read())).MemoryText;
            if(closing || !ready || unloading || owner!=server)return;
            Text("LiveMemory",memory);
            if(withHealth){
                Dictionary<string,object> health=null;
                try{health=await ReadHealth(samplePort);}
                catch(HttpRequestException){}catch(TaskCanceledException){}catch(ArgumentException){}catch(InvalidOperationException){}
                if(!closing && ready && !unloading && owner==server)Text("LiveMemoryWarning",MachineDiagnostics.EngineWarning(health));
            }
        }finally{readingPerformance=false;}
    }
    async Task<Dictionary<string,object>> ReadHealth(int servicePort) {
        using(var request=new HttpRequestMessage(HttpMethod.Get,"http://127.0.0.1:"+servicePort+"/health"))
        using(var call=new ApiCall(telemetry,"/health",CancellationToken.None))
        using(var response=await call.Get(local,request,HttpCompletionOption.ResponseContentRead)){
            response.EnsureSuccessStatusCode();
            return Storage.Json.Deserialize<Dictionary<string,object>>(await response.Content.ReadAsStringAsync());
        }
    }
    async void CheckUpdate(bool manual){
        if(updateCheck!=null){if(manual)Btn("UpdateButton").Content="正在检查更新…";return;}
        if(pendingUpdate!=null || closing)return;
        updateCheck=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var button=Btn("UpdateButton");
        if(manual)button.Content="正在检查更新…";
        try{
            var next=await updates.Prepare(updateCheck.Token);
            if(closing)return;
            pendingUpdate=next;
            if(next!=null){
                button.Content="更新至 "+next.Version.ToString(3);
                button.ToolTip="将在退出时自动更新。空闲时点击可立即重启更新。";
                Trace("新版 "+next.Version.ToString(3)+" 已就绪，退出时将自动更新。");
            }else if(manual){Trace("v"+Services.VersionText+" · 当前发布渠道暂无新版");button.ToolTip="已检查，当前发布渠道暂无新版。";}
        }catch(Exception ex){
            if(!closing){button.ToolTip="暂时无法检查更新，点击重试。";if(manual)Trace("检查更新失败 · "+Tail(ex.Message));}
        }finally{
            updateCheck.Dispose();updateCheck=null;
            if(!closing){if(pendingUpdate==null)button.Content="v"+Services.VersionText+" · 检查更新";Refresh();}
        }
    }
    void UpdatePrompt() {
        string file=String.IsNullOrWhiteSpace(settings.template)?"选择提示词…":Path.GetFileName(settings.template);
        Btn("BrowsePrompt").Content=(settings.preset=="custom"?file:"使用自定义提示词…");
        Btn("BrowsePrompt").ToolTip=settings.template??"选择 UTF-8 文本文件";
    }
    void PickPrompt() {
        var d=new Microsoft.Win32.OpenFileDialog{Title="选择游戏提示词",Filter="提示词 (*.txt;*.md)|*.txt;*.md|所有文件 (*.*)|*.*"};
        if(d.ShowDialog(main)==true){settings.template=d.FileName;Get<ComboBox>("GamePreset").SelectedItem=presets.Last();UpdatePrompt();Sync();}
    }
    void Pick(string id) {
        using(var d=new Forms.FolderBrowserDialog()){
            d.Description=id=="ModelPath"?"选择模型目录（包含权重和 config.json），或选择下载目录":"选择 Lumine2 源码根目录，或选择空目录安装";
            d.SelectedPath=Box(id).Text;
            if(d.ShowDialog()==Forms.DialogResult.OK){Box(id).Text=d.SelectedPath;Sync();Refresh();}
        }
    }
    static string Full(string input){
        if(String.IsNullOrWhiteSpace(input))throw new InvalidOperationException("请填写运行环境和模型的目录。");
        return Path.GetFullPath(Path.IsPathRooted(input.Trim())?input.Trim():Path.Combine(Storage.Base,input.Trim()));
    }
    void Sync(bool inspectChanges=true) {
        string runtime=Full(Box("RuntimePath").Text),model=Full(Box("ModelPath").Text);
        bool changed=settings.runtime!=runtime || settings.model!=model;
        settings.runtime=runtime;settings.model=model;
        if(worker==null && !String.IsNullOrWhiteSpace(Box("GoalInput").Text))settings.goal=Box("GoalInput").Text.Trim();
        settings.Save();
        if(changed && inspectChanges)CheckMachine();
    }
    void RefreshWindows(){RefreshWindows(false);}
    void RefreshWindows(bool preferPreset) {
        var windows=Desktop.Windows();var box=Get<ComboBox>("TargetWindow");var old=box.SelectedItem as Target;
        var preset=Get<ComboBox>("GamePreset").SelectedItem as Preset;
        box.ItemsSource=windows;
        var match=preset==null?null:windows.FirstOrDefault(t=>String.Equals(t.Process,preset.Exe,StringComparison.OrdinalIgnoreCase));
        var previous=old==null?null:windows.FirstOrDefault(t=>t.Handle==old.Handle&&t.Pid==old.Pid);
        box.SelectedItem=preferPreset?(match??previous):(previous??match);
    }
    void Refresh() {
        bool rt=Storage.RuntimeReady(settings.runtime),mo=Storage.ModelReady(settings.model);
        bool free=server==null && installer==null && transfer==null;
        Btn("UpdateButton").IsEnabled=pendingUpdate==null || (free && worker==null);
        Text("RuntimeState",installer!=null?"正在安装":rt?"已就绪":"待安装");
        Text("ModelState",transfer!=null?"下载 / 校验中":mo?"已就绪":"待下载");
        foreach(var b in new[]{"RuntimePath","ModelPath","PickRuntime","PickModel","SetupRuntime","DownloadModel"})
            Get<FrameworkElement>(b).IsEnabled=free;
        Btn("CancelDownload").IsEnabled=transfer!=null;
        Btn("LoadModel").IsEnabled=free;Btn("UnloadModel").IsEnabled=server!=null && worker==null && !unloading;
        Btn("RunGame").IsEnabled=ready && worker==null && !savingRecording;Btn("StopGame").IsEnabled=worker!=null&&!stopPending;
        Btn("RunGame").Visibility=worker==null?Visibility.Visible:Visibility.Collapsed;
        var pause=Btn("PauseGame");
        pause.Visibility=worker!=null?Visibility.Visible:Visibility.Collapsed;
        pause.IsEnabled=worker!=null&&!stopPending;
        pause.Content=manuallyPaused?"继续运行":"暂停接管";
        var warning=Get<TextBlock>("RunModelWarning");
        warning.Visibility=!ready && worker==null?Visibility.Visible:Visibility.Collapsed;
        if(warning.Visibility==Visibility.Visible){
            if(unloading)warning.Text="正在卸载模型，请等待卸载完成。";
            else if(server!=null)warning.Text="正在加载模型，就绪后即可开始运行。";
            else if(!free)warning.Text="正在准备模型与环境，完成后请点击「加载模型」。";
            else if(!rt || !mo)warning.Text="模型未加载。请先在「模型与环境」准备环境和权重，再点击「加载模型」。";
            else warning.Text="模型未加载。请先点击上方的「加载模型」。";
        }
        Btn("PreviewFrame").IsEnabled=worker!=null && haveFrame && !stopPending;
        foreach(var b in new[]{"GamePreset","TargetWindow","BrowsePrompt","RefreshWindows"})Get<FrameworkElement>(b).IsEnabled=worker==null && recording==null;
        RefreshRecordingControls();
    }
    async void Download() {
        if(transfer!=null||server!=null||installer!=null)return;
        try {
            Sync();transfer=new CancellationTokenSource();Refresh();
            Text("DownloadStatus","连接官方模型仓库…");Trace("开始下载或校验 LumineResearch/Lumine2");
            var prog=new Progress<Transfer>(v=>{
                if(closing||transfer==null)return;
                double gb=1073741824.0;Get<ProgressBar>("TransferProgress").Value=100.0*v.Done/v.Total;
                Text("DownloadStatus",String.Format("{0}    {1:F2} / {2:F2} GiB",v.Message,v.Done/gb,v.Total/gb));
            });
            await ModelDownload.Download(settings.model,prog,transfer.Token,telemetry);
            telemetry.Event(Usage.ModelVerified);
            Text("DownloadStatus","全部模型文件已通过 SHA-256 校验");Get<ProgressBar>("TransferProgress").Value=100;Trace("模型校验完成");
        } catch(OperationCanceledException){Text("DownloadStatus","下载已暂停，再次下载会继续。");}
        catch(Exception ex){Fail(ex.Message);}
        finally{if(transfer!=null)transfer.Dispose();transfer=null;if(!closing){Refresh();CheckMachine();}}
    }
    async void Install() {
        if(installer!=null||server!=null||transfer!=null)return;
        try {
            Sync();Storage.RebindManagedPython(settings.runtime);Text("DownloadStatus","准备 Windows 原生环境…");Trace("准备 Windows 原生环境");
            string script=Storage.Tool("install.ps1");
            var child=new Child(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe"),
                "-NoProfile -ExecutionPolicy Bypass -File "+Child.Quote(script)+" -Destination "+Child.Quote(settings.runtime)+" -Storage "+Child.Quote(Storage.Data),
                Storage.Data,s=>Ui(delegate{Text("DownloadStatus",Tail(s));}),s=>Ui(delegate{Text("DownloadStatus",Tail(s));Trace(Tail(s));}));
            installer=child;Refresh();int code=await child.Completion;
            if(!closing){if(code==0 && Storage.RuntimeReady(settings.runtime)){Text("DownloadStatus","运行环境已就绪");Trace("推理和截图组件安装完成");}
                         else {Trace("环境安装失败，退出码 "+code);Status("安装未完成，详见会话记录");}}
        } catch(Exception ex){Fail(ex.Message);}
        finally{if(installer!=null)installer.Dispose();installer=null;if(!closing){Refresh();CheckMachine();}}
    }
    static string Tail(string s){return s.Length>280?s.Substring(0,280)+"…":s;}
    static int FreePort(){var l=new TcpListener(IPAddress.Loopback,0);l.Start();try{return ((IPEndPoint)l.LocalEndpoint).Port;}finally{l.Stop();}}
    async void Load(){
        if(server!=null||installer!=null||transfer!=null)return;
        Child owned=null;
        try{
            Sync();Refresh();
            if(!Storage.RuntimeReady(settings.runtime)||!Storage.ModelReady(settings.model)){Nav("Library");Text("DownloadStatus","请先准备运行环境和模型，或选择已有目录。");return;}
            Storage.RebindManagedPython(settings.runtime);
            port=FreePort();serverTail="";ready=false;Status("加载模型权重");Trace("启动本机推理服务");
            var env=new Dictionary<string,string>{{"MODEL_PATH",settings.model},{"HF_HUB_OFFLINE","1"},{"TRANSFORMERS_OFFLINE","1"}};
            string serverRoot=Path.Combine(settings.runtime,"server");
            string workingDirectory=serverRoot;
            if(File.Exists(Path.Combine(settings.runtime,".lumine-managed-python"))){
                // Triton's Windows getenv decodes ANSI bytes as UTF-8. Keep the
                // cache variables ASCII even when the portable folder is Chinese.
                workingDirectory=Path.Combine(Storage.Data,"cache");
                env["PYTHONPATH"]=serverRoot;
                foreach(var item in new[]{new[]{"TRITON_CACHE_DIR","triton"},new[]{"CUDA_CACHE_PATH","cuda"},new[]{"TORCH_EXTENSIONS_DIR","torch"}}){
                    Directory.CreateDirectory(Path.Combine(workingDirectory,item[1]));env[item[0]]=item[1];
                }
            }
            serverLog=Path.Combine("logs","server",NewLogId()+".jsonl");
            string logPath=Path.Combine(Storage.Data,serverLog);
            Directory.CreateDirectory(Path.GetDirectoryName(logPath));
            string args=(workingDirectory!=serverRoot?"-P ":"")+"-X utf8 -m sash.server --host 127.0.0.1 --port "+port+" --idle-reset-secs 3600 --log-file "+Child.Quote(logPath);
            owned=new Child(Storage.ServerPython(settings.runtime),args,workingDirectory,
                s=>ServerLine(s),s=>ServerLine(s),env);
            server=owned;Refresh();
            var deadline=DateTime.UtcNow.AddMinutes(15);
            while(!closing && server==owned && !owned.Completion.IsCompleted && DateTime.UtcNow<deadline) {
                try {
                    var obj=await ReadHealth(port);
                    if(obj.ContainsKey("status") && Convert.ToString(obj["status"])=="ok" && obj.ContainsKey("reasoning")){
                        if(server!=owned||closing)return;
                        if(unloading)break;
                        ready=true;telemetry.Event(Usage.ModelLoaded);Status("模型已就绪");Trace("推理服务就绪 · 本机端口 "+port);
                        engineReportsOffload=obj.ContainsKey("offload");
                        latency.Clear();Text("LiveLatency","");
                        Text("LiveMemory","正在读取显存…");Text("LiveMemoryWarning",MachineDiagnostics.EngineWarning(obj));
                        Get<StackPanel>("PerformancePanel").Visibility=Visibility.Visible;
                        performanceTimer.Start();ReadPerformance();Refresh();break;
                    }
                }catch(HttpRequestException){}catch(TaskCanceledException){}
                await Task.Delay(550);
            }
            if(!ready && !unloading && server==owned && !owned.Completion.IsCompleted && !closing)throw new TimeoutException("模型加载超时。"+serverTail);
            int code=await owned.Completion;
            if(!closing && server==owned){
                server=null;ready=false;StopRun();
                if(unloading){unloading=false;Status("模型已卸载");Trace("模型已卸载");}
                else Fail("服务已退出（"+code+"） "+serverTail);
                Refresh();
            }
        }catch(Exception ex){if(!closing && (server==owned||owned==null)){server=null;ready=false;Fail(ex.Message);Refresh();}}
        finally{
            if(server==null || server==owned){
                performanceTimer.Stop();engineReportsOffload=false;
                Get<StackPanel>("PerformancePanel").Visibility=Visibility.Collapsed;
            }
            if(owned!=null)owned.Dispose();
        }
    }
    void ServerLine(string s){
        bool error=s.Contains("Traceback") || s.Contains("Error") || s.Contains("Exception");
        bool weights=s.IndexOf("Loading weights",StringComparison.OrdinalIgnoreCase)>=0;
        bool warming=s.IndexOf("graph]",StringComparison.OrdinalIgnoreCase)>=0 || s.Contains("Warmup");
        if(!error && !weights && !warming)return;
        Ui(delegate {
            if(server==null || unloading)return;
            if(error){serverTail=Tail(s);Trace(serverTail);}
            if(ready)return;
            if(weights)Status("读取模型权重");
            else if(warming)Status("预热 GPU 推理引擎");
        });
    }
    void Unload(){
        if(worker!=null || server==null || unloading)return;
        unloading=true;ready=false;Status("正在卸载模型");Refresh();server.Kill();
    }
    void Stage(string s){Text("LiveStage",s);hud.Stage(s);}
    void SubmitGoal(string s){
        s=(s??"").Trim();if(s.Length==0||s.Length>2048){Stage("请填写 1 到 2048 字的目标");return;}
        if(worker!=null){
            if(stopPending || !worker.Send(new{cmd="goal",text=s}))return;
            desiredVersion++;haveFrame=false;Btn("PreviewFrame").IsEnabled=false;
        }
        Box("GoalInput").Text=s;settings.goal=s;settings.Save();
        Trace("你 · "+s);if(worker==null)Text("LiveStage","目标已保存");else if(!manuallyPaused)Stage("正在切换目标");
    }
    void TogglePause(bool fromConsole){
        if(worker==null || stopPending)return;
        bool pause=!manuallyPaused;
        if(!worker.Send(new{cmd="pause",active=pause}))return;
        manuallyPaused=pause;
        if(pause){
            pauseVersion=++desiredVersion;haveFrame=false;
            Text("LiveAction","");Stage("正在释放键鼠");
        }else{
            Stage("正在恢复");Status("会话运行中");
            var target=Get<ComboBox>("TargetWindow").SelectedItem as Target;
            if(fromConsole && !hud.IsComposing && target!=null && Desktop.BelongsTo(target.Handle,target.Pid)){
                main.WindowState=WindowState.Minimized;Desktop.Focus(target.Handle);
            }
        }
        Refresh();
    }
    void RegisterSessionHotkeys(){
        if(!Desktop.RegisterHotKey(hwnd,2,0x4002,0x7b))throw new InvalidOperationException("Ctrl+F12 已被其他程序占用，请先释放停止快捷键。");
        if(!Desktop.RegisterHotKey(hwnd,1,0x4003,0x20))throw new InvalidOperationException("Ctrl+Alt+Space 已被其他程序占用，请先释放聊天快捷键。");
        if(!Desktop.RegisterHotKey(hwnd,3,0x4002,0x7A))
            Trace("Ctrl+F11 已被其他程序占用，可在控制台点击「暂停接管」。");
    }
    void ReleaseSessionHotkeys(){
        if(hwnd==IntPtr.Zero)return;
        foreach(var id in new[]{1,2,3})Desktop.UnregisterHotKey(hwnd,id);
    }
    async void Run(){
        if(!ready || worker!=null || savingRecording)return;Child child=null;
        try{
            Sync();var target=Get<ComboBox>("TargetWindow").SelectedItem as Target;
            if(target==null)throw new InvalidOperationException("请选择一个已打开的目标窗口。");
            if(settings.preset=="custom" && (String.IsNullOrEmpty(settings.template)||!File.Exists(settings.template)))throw new InvalidOperationException("请先选择该窗口使用的提示词文件。");
            if(String.IsNullOrWhiteSpace(Box("GoalInput").Text))throw new InvalidOperationException("请填写本次目标。");
            var live=Desktop.Windows().FirstOrDefault(t=>t.Handle==target.Handle&&t.Pid==target.Pid);
            if(live==null)throw new InvalidOperationException("目标窗口已关闭，请刷新列表。");
            RegisterSessionHotkeys();
            lastVersion=0;desiredVersion=1;pauseVersion=0;manuallyPaused=false;workerTail="";stopPending=false;haveFrame=false;
            latency.Clear();Text("LiveLatency","");
            var a="-u -X utf8 "+Child.Quote(Storage.Tool("session.py"))+" --hwnd "+target.Handle.ToInt64()+" --pid "+target.Pid+" --port "+port;
            child=new Child(Storage.ClientPython(settings.runtime),a,Path.Combine(settings.runtime,"client"),
                s=>Ui(delegate{if(worker==child)WorkerEvent(s);}),s=>Ui(delegate{if(worker==child)workerTail=Tail(s);}),
                new Dictionary<string,string>{{"PYTHONPATH",Path.Combine(settings.runtime,"client")},{"NO_PROXY","127.0.0.1,localhost,::1"}});
            worker=child;
            sessionFolder=Path.Combine(Storage.Data,"logs","sessions",NewLogId());
            child.Send(new{goal=settings.goal,preset=settings.preset=="custom"?"genshin_impact_cn":settings.preset,template=settings.preset=="custom"?settings.template:null,
                journal=sessionFolder,launcher_version=Services.VersionText,model=settings.model,window=target.Title,
                launcher_log=launcherLog,server_log=serverLog,recording=recordingRelativePath});
            hud.Attach(target.Handle,target.Pid);hud.ResetThought();hud.Show();
            Text("LiveThought","等待模型输出…");Text("LiveAction","");Stage("连接目标窗口");Status("会话运行中");Refresh();
            Trace("启动会话 · "+target.Title);main.WindowState=WindowState.Minimized;Desktop.Focus(target.Handle);
            if(settings.autoRecord && recording==null)StartRecording(target,true);
            int code=await child.Completion;
            if(!closing && code!=0 && !stopPending){Trace("会话退出 · "+workerTail);Text("LiveStage","会话出错 · "+workerTail);}
        }catch(Exception ex){if(!closing)Fail(ex.Message);}
        finally{
            if(recording!=null && sessionRecording)StopRecording();
            if(child!=null)child.Dispose();EndTrackedSession();worker=null;stopPending=false;haveFrame=false;
            manuallyPaused=false;sessionFolder=null;ReleaseSessionHotkeys();
            if(!closing){hud.EndCompose();hud.Hide();hud.Attach(IntPtr.Zero);if(child!=null){main.WindowState=WindowState.Normal;main.Activate();Status(ready?"模型已就绪":"服务已停止");Trace("会话已结束");}Refresh();}
        }
    }
    void EndTrackedSession(){
        if(!sessionStarted)return;
        sessionStarted=false;telemetry.Event(Usage.GameStopped);
    }
    void WorkerEvent(string line){
        Dictionary<string,object> m;
        try{m=Storage.Json.Deserialize<Dictionary<string,object>>(line);}catch{return;}
        if(m==null||!m.ContainsKey("event"))return;
        string type=(string)m["event"];
        if(type=="journalError"){Fail("会话日志写入失败 · "+Convert.ToString(m["detail"]));return;}
        if(type=="paused"){
            if(!stopPending && manuallyPaused && Convert.ToInt32(m["version"])==pauseVersion){
                Stage("已暂停 · 手动接管");Status("会话已暂停");Trace("手动接管 · Ctrl+F11 继续");
            }
            return;
        }
        if(type=="inputsReleased"){if(!stopPending)hud.InputsReleased(Convert.ToInt32(m["request"]));return;}
        if(type=="api"){
            int status;long duration;
            if(m.ContainsKey("method") && m.ContainsKey("path") && m.ContainsKey("status") && m.ContainsKey("duration") &&
               Int32.TryParse(Convert.ToString(m["status"]),out status) && Int64.TryParse(Convert.ToString(m["duration"]),out duration))
                telemetry.Api(m["method"] as string,m["path"] as string,status,duration);
            return;
        }
        if(type=="applied" && !sessionStarted){sessionStarted=true;telemetry.Event(Usage.GameStarted);}
        if(type=="preview"){
            try{
                var bitmap=new BitmapImage();
                using(var data=new MemoryStream(Convert.FromBase64String((string)m["jpeg"]))){
                    bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=data;bitmap.EndInit();
                }
                bitmap.Freeze();
                if(preview==null){
                    preview=new Window{Width=740,Height=465,Owner=main,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Brushes.Black};
                    AutomationProperties.SetAutomationId(preview,"PreviewWindow");
                    preview.Activated+=delegate{telemetry.Screen("Preview");};
                    preview.Closed+=delegate{preview=null;};
                }
                preview.Title="模型收到的画面 · 第 "+Convert.ToString(m["step"])+" 帧";preview.Content=new Image{Source=bitmap,Stretch=Stretch.Uniform};preview.Show();preview.Activate();
            }catch(Exception ex){Fail(ex.Message);}
            return;
        }
        if(type=="stage"){if(!stopPending && !manuallyPaused)Stage((string)m["value"]);return;}
        if(m.ContainsKey("version") && Convert.ToInt32(m["version"])<desiredVersion)return;
        if(type=="accepted"){if(!manuallyPaused)Stage("正在切换目标");return;}
        if(type=="applied"){lastVersion=Convert.ToInt32(m["version"]);hud.SetGoal((string)m["goal"]);hud.ResetThought();Text("LiveThought","等待新目标的模型输出…");Trace("目标生效 · "+(string)m["goal"]);return;}
        if(type=="error"||type=="stopped"){
            if(type=="error")telemetry.WorkerError();
            workerTail=Convert.ToString(m["detail"]);Trace("会话 · "+workerTail);Stage(workerTail);return;
        }
        if(type=="result" && Convert.ToInt32(m["version"])==lastVersion){
            haveFrame=true;Btn("PreviewFrame").IsEnabled=!stopPending;
            string thought=Convert.ToString(m["thought"]),action=Convert.ToString(m["action"]);
            int ms=Convert.ToInt32(m["ms"]);hud.Result(thought,action,ms);
            latency.Add(ms);Text("LiveLatency",latency.Text);
            if(!String.IsNullOrWhiteSpace(thought)){Text("LiveThought",thought);Trace("模型 · "+thought);}
            Text("LiveAction",action+"   ·   "+ms+" ms");
        }
    }
    async void StopRun(){
        var child=worker;if(child==null||stopPending)return;stopPending=true;hud.EndCompose();Stage("正在停止并释放按键");Refresh();
        child.Send(new{cmd="stop"});
        if(await Task.WhenAny(child.Completion,Task.Delay(1800))!=child.Completion && worker==child)child.Kill();
    }
    IntPtr Messages(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled){
        if(msg==0x0312 && worker!=null){
            if(w.ToInt32()==2){StopRun();handled=true;}
            if(w.ToInt32()==3){TogglePause(false);handled=true;}
            if(w.ToInt32()==1&&!stopPending){try{hud.ToggleCompose();}catch(Exception ex){Stage(ex.Message);}handled=true;}
        }
        return IntPtr.Zero;
    }
}
internal static class Program {
    [STAThread] public static int Main(string[] args) {
        if(args.Length==1 && args[0]=="--child")return Child.Host();
        if(args.Length>0 && args[0]=="--apply-update")return Updates.Apply(args);
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        Telemetry tracking=null;
        try{
            Desktop.SetProcessDpiAwarenessContext(new IntPtr(-4));
            using(var mutex=new Mutex(false,@"Local\Lumine2PortableLauncher-v1")){
                bool owns;
                try{owns=mutex.WaitOne(0);}catch(AbandonedMutexException){owns=true;}
                if(!owns){MessageBox.Show("启动器已打开。","Lumine 2 Launcher");return 1;}
                try{
                    var settings=Settings.Load();
                    var services=Services.Embedded();
                    tracking=new Telemetry(services,settings.usageStatistics??true);
                    tracking.Start();
                    var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                    app.Deactivated+=delegate{tracking.Flush();};
                    app.DispatcherUnhandledException+=(s,e)=>tracking.Error(e.Exception,true);
                    AppDomain.CurrentDomain.UnhandledException+=(s,e)=>tracking.Error(e.ExceptionObject as Exception,e.IsTerminating);
                    TaskScheduler.UnobservedTaskException+=(s,e)=>tracking.Error(e.Exception,false);
                    Window window;
                    using(var stream=Storage.Resource("Main.xaml"))window=(Window)XamlReader.Load(stream);
                    app.MainWindow=window;
                    var owner=new Launcher(window,settings,services,tracking);
                    int code=app.Run(window);GC.KeepAlive(owner);return code;
                }finally{mutex.ReleaseMutex();}
            }
        }catch(Exception ex){
            try{if(tracking!=null)tracking.Error(ex,true);}
            finally{
                try{Directory.CreateDirectory(Storage.Data);File.WriteAllText(Path.Combine(Storage.Data,"startup-error.txt"),ex.ToString());}catch{}
                MessageBox.Show(ex.GetBaseException().Message,"Lumine 2 Launcher");
            }
            return 1;
        }
    }
}
}

