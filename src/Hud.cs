using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Lumine {
internal sealed class Hud : Window {
    readonly TextBlock phase,reason,action,heading,hint,metrics,previousGoal;
    readonly TextBlock recordingBadge;
    readonly Border composer;
    readonly TextBox nativeInput;
    readonly Button sendButton;
    bool imeComposing;
    readonly StackPanel modelOutput;
    IntPtr handle,keyboard,target;
    HookFn callback;
    readonly Action<string> submit;
    readonly Action<bool,int> editingChanged;
    bool pausePending;
    int editRequest;
    readonly DispatcherTimer anchor;
    bool f8Down,f8Captured;
    const int F8=0x77;
    const string ShortcutHint="F8 更改目标   ·   Ctrl+F11 暂停 / 继续   ·   Ctrl+F12 停止";
    bool showFps,showFrameTime,showInference;
    int inferenceMs=-1,gamePid;
    GameFrames frames;
    int lastX=Int32.MinValue,lastY=Int32.MinValue;
    static SolidColorBrush B(string color){return (SolidColorBrush)new BrushConverter().ConvertFromString(color);}
    static readonly Brush PassiveSurface=B("#59141C32"), EditingSurface=B("#BA141C32");
    static readonly System.Windows.Media.Effects.DropShadowEffect TextShadow=MakeTextShadow();
    static System.Windows.Media.Effects.DropShadowEffect MakeTextShadow(){
        var shadow=new System.Windows.Media.Effects.DropShadowEffect{Color=Colors.Black,Opacity=.95,BlurRadius=3,ShadowDepth=1};
        shadow.Freeze();return shadow;
    }
    static TextBlock Label(string text,int size,string color,bool bold=false) {
        return new TextBlock{Text=text,FontSize=size,Foreground=B(color),Effect=TextShadow,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,2),TextTrimming=TextTrimming.CharacterEllipsis};
    }
    public Hud(Action<string> send,Action<bool,int> onEditingChanged) {
        submit=send;editingChanged=onEditingChanged;
        Title="Lumine 2 · 运行悬浮层";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;ShowInTaskbar=false;Topmost=true;Width=410;SizeToContent=SizeToContent.Height;
        AllowsTransparency=true;FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");Background=PassiveSurface;
        var stack=new StackPanel{Margin=new Thickness(17,12,17,12)};
        var top=new DockPanel();var lamp=new Border{Width=7,Height=7,CornerRadius=new CornerRadius(4),Background=B("#FFCF63"),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        recordingBadge=Label("● REC",12,"#FFAC96",true);recordingBadge.Visibility=Visibility.Collapsed;
        DockPanel.SetDock(recordingBadge,Dock.Right);top.Children.Add(recordingBadge);
        top.Children.Add(lamp);top.Children.Add(Label("Lumine 2",13,"#FFDA80",true));stack.Children.Add(top);
        phase=Label("连接模型",18,"#F0F4FA",true);stack.Children.Add(phase);
        metrics=Label("",14,"#FFDA80");metrics.Visibility=Visibility.Collapsed;stack.Children.Add(metrics);
        modelOutput=new StackPanel();stack.Children.Add(modelOutput);
        heading=Label("最近的模型思考",10,"#A4AEC0");heading.Margin=new Thickness(0,8,0,0);modelOutput.Children.Add(heading);
        reason=Label("等待模型输出…",15,"#DCE2EC");reason.MaxHeight=102;modelOutput.Children.Add(reason);
        action=Label("",13,"#B3C9D3");modelOutput.Children.Add(action);
        composer=new Border{Margin=new Thickness(0,9,0,2),Padding=new Thickness(9),Visibility=Visibility.Collapsed};
        var editPanel=new StackPanel();
        composer.Child=new ScrollViewer{Content=editPanel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        editPanel.Children.Add(Label("修改游戏目标",21,"#FFDA80",true));
        previousGoal=Label("",15,"#CFDBE4");previousGoal.MaxHeight=60;editPanel.Children.Add(previousGoal);
        nativeInput=new TextBox{FontSize=19,MinHeight=90,MaxHeight=150,MaxLength=2048,TextWrapping=TextWrapping.Wrap,
            AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(10,7,10,7),
            Margin=new Thickness(0,7,0,0),Foreground=B("#EDF4FA"),Background=B("#55202F40"),CaretBrush=Brushes.White};
        System.Windows.Automation.AutomationProperties.SetName(nativeInput,"新目标");
        InputMethod.SetIsInputMethodEnabled(nativeInput,true);
        TextCompositionManager.AddPreviewTextInputStartHandler(nativeInput,TrackComposition);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(nativeInput,TrackComposition);
        nativeInput.AddHandler(TextCompositionManager.PreviewTextInputEvent,new TextCompositionEventHandler(delegate{imeComposing=false;}),true);
        nativeInput.PreviewKeyDown+=NativeKeyDown;
        editPanel.Children.Add(nativeInput);
        sendButton=new Button{Content="发送目标",Padding=new Thickness(16,5,16,5),Margin=new Thickness(0,8,0,0),
            HorizontalAlignment=HorizontalAlignment.Right,FontSize=15};
        sendButton.Click+=delegate{SubmitNative();};editPanel.Children.Add(sendButton);stack.Children.Add(composer);
        hint=Label(ShortcutHint,10,"#9BAAC0");stack.Children.Add(hint);
        Content=stack;
        SourceInitialized+=delegate {
            handle=new WindowInteropHelper(this).Handle;
            Desktop.SetWindowLong(handle,-20,Desktop.GetWindowLong(handle,-20)|0x08000000|0x80|0x20);
            Desktop.SetWindowDisplayAffinity(handle,0x11);
            Desktop.Decorate(handle,true);
            HwndSource.FromHwnd(handle).AddHook(Hook);
            Position();
        };
        anchor=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(600)};
        anchor.Tick+=delegate {if(IsVisible){Position();RefreshMetrics();}};
        SizeChanged+=delegate{if(IsVisible)Position();};
        Activated+=delegate{if(IsComposing)Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(FocusNativeEditor));};
        IsVisibleChanged+=delegate{
            if(IsVisible){StartKeyboard();lastX=Int32.MinValue;Position();anchor.Start();}
            else {StopKeyboard();anchor.Stop();}
            UpdateSampler();
        };
        Closed+=delegate{StopKeyboard();anchor.Stop();StopSampler();};
    }
    IntPtr Hook(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled) {
        if(IsComposing){
            if(msg==0x010E)imeComposing=false; // WM_IME_ENDCOMPOSITION
            return IntPtr.Zero;
        }
        if(msg==0x21){handled=true;return new IntPtr(3);}
        if(msg==0x84){handled=true;return new IntPtr(-1);}
        return IntPtr.Zero;
    }
    public void Attach(IntPtr hwnd,int pid=0){
        StopSampler();target=hwnd;gamePid=pid;inferenceMs=-1;SetGoal("");
        UpdateSampler();if(handle!=IntPtr.Zero)Position();
    }
    public void SetGoal(string goal){previousGoal.Text="当前目标  "+goal;}
    public void Configure(bool fps,bool frameTime,bool inference){
        showFps=fps;showFrameTime=frameTime;showInference=inference;UpdateSampler();RefreshMetrics();
    }
    void StopSampler(){if(frames!=null){frames.Dispose();frames=null;}}
    void UpdateSampler(){
        if(!IsVisible||gamePid<=0||(!showFps&&!showFrameTime)){StopSampler();return;}
        if(frames==null)frames=new GameFrames(gamePid);
    }
    void RefreshMetrics(){
        bool failed=false;
        double ms=frames==null?0:frames.Read(out failed);
        string missing=failed?"不可用":"—";
        var items=new System.Collections.Generic.List<string>(3);
        if(showFps)items.Add("FPS  "+(ms>0?(1000/ms).ToString("0"):missing));
        if(showFrameTime)items.Add("帧耗时  "+(ms>0?ms.ToString("0.0")+" ms":missing));
        if(showInference)items.Add("推理  "+(inferenceMs>=0?inferenceMs+" ms":"—"));
        metrics.Text=String.Join("   ·   ",items);metrics.Visibility=items.Count>0&&!IsComposing?Visibility.Visible:Visibility.Collapsed;
    }
    [StructLayout(LayoutKind.Sequential)] struct RectPx{public int left,top,right,bottom;}
    [StructLayout(LayoutKind.Sequential)] struct PointPx{public int x,y;}
    [DllImport("user32")] static extern bool GetClientRect(IntPtr hwnd,out RectPx rect);
    [DllImport("user32")] static extern bool ClientToScreen(IntPtr hwnd,ref PointPx origin);
    void Position() {
        if(handle==IntPtr.Zero) return;
        var area=Forms.Screen.FromHandle(target==IntPtr.Zero?handle:target).WorkingArea;
        double scale=Math.Max(1,Desktop.GetDpiForWindow(handle)/96.0);
        var origin=new PointPx();RectPx bounds;
        if(target!=IntPtr.Zero){
            var foreground=Desktop.GetForegroundWindow();
            if((foreground!=target && !(IsComposing && foreground==handle)) || !GetClientRect(target,out bounds) || !ClientToScreen(target,ref origin)){
                if(IsComposing)EndCompose();Opacity=0;return;
            }
            area=System.Drawing.Rectangle.Intersect(area,new System.Drawing.Rectangle(origin.x,origin.y,bounds.right,bounds.bottom));
            if(area.Width<50||area.Height<50){Opacity=0;return;}
        }
        Opacity=1;
        double desired=Math.Min(IsComposing?740:410,Math.Max(48,area.Width/scale-16));
        if(IsComposing)composer.MaxHeight=Math.Max(72,area.Height/scale-130);
        if(Width!=desired)Width=desired;
        int w=(int)Math.Ceiling(Width*scale),h=(int)Math.Ceiling(ActualHeight*scale),pad=(int)Math.Round(12*scale);
        int x=IsComposing?area.Left+(area.Width-w)/2:area.Right-w-pad;
        // Keep the editor above the game's health and hotbar while it grows upwards.
        int bottomInset=(int)Math.Round(Math.Min(96*scale,area.Height*0.14));
        int y=IsComposing?area.Bottom-bottomInset-h:area.Top+pad;
        x=Math.Max(area.Left,x);y=Math.Max(area.Top,Math.Min(y,area.Bottom-h));
        if(x==lastX && y==lastY)return;lastX=x;lastY=y;
        Desktop.SetWindowPos(handle,new IntPtr(-1),x,y,0,0,0x15);
    }
    public void Stage(string s){phase.Text=s;}
    public void SetRecording(bool active){recordingBadge.Visibility=active?Visibility.Visible:Visibility.Collapsed;}
    public void Result(string thought,string keys,int ms){
        if(!String.IsNullOrWhiteSpace(thought)) reason.Text=thought;
        action.Text=keys;inferenceMs=ms;RefreshMetrics();
    }
    public void ResetThought(){reason.Text="等待新目标的模型输出…";action.Text="";inferenceMs=-1;RefreshMetrics();}
    internal bool TracksRecordingTarget(IntPtr game){return target==game && game!=IntPtr.Zero;}
    internal static System.Windows.Media.Imaging.BitmapSource RecordingImage(Hud hud,double width,double scale){
        bool editing=hud!=null && hud.IsComposing;
        var lines=new StackPanel();
        lines.Children.Add(Label("Lumine 2    ● REC",14,"#FFDA80",true));
        if(editing){
            lines.Children.Add(Label("修改游戏目标",20,"#F0F4FA",true));
            lines.Children.Add(Label(hud.previousGoal.Text,13,"#B3C9D3"));
            lines.Children.Add(Label(hud.nativeInput.Text,17,"#FFFFFF"));
        }else{
            lines.Children.Add(Label(hud==null?"手动录制":hud.phase.Text,18,"#FFFFFF",true));
            if(hud!=null){
                if(hud.metrics.Visibility==Visibility.Visible)lines.Children.Add(Label(hud.metrics.Text,14,"#FFDA80"));
                lines.Children.Add(Label(hud.heading.Text,10,"#A4AEC0"));
                var thought=Label(hud.reason.Text,15,"#DCE2EC");thought.MaxHeight=102;lines.Children.Add(thought);
                lines.Children.Add(Label(hud.action.Text,13,"#B3C9D3"));
            }
        }
        var panel=new Border{Width=width,MaxHeight=editing?360:320,ClipToBounds=true,Padding=new Thickness(17,12,17,12),
            Background=editing?EditingSurface:B("#AF141C32"),Child=lines};
        TextElement.SetFontFamily(panel,new FontFamily("Segoe UI, Microsoft YaHei UI"));
        panel.Measure(new Size(width,Double.PositiveInfinity));panel.Arrange(new Rect(panel.DesiredSize));panel.UpdateLayout();
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(panel.ActualWidth*scale)),
            Math.Max(1,(int)Math.Ceiling(panel.ActualHeight*scale)),96*scale,96*scale,PixelFormats.Pbgra32);
        bitmap.Render(panel);return bitmap;
    }
    internal string RecordingContent(){
        return String.Join("\n",phase.Text,metrics.Text,metrics.Visibility.ToString(),recordingBadge.Visibility.ToString(),reason.Text,action.Text,
            IsComposing.ToString(),IsComposing?previousGoal.Text:"",IsComposing?nativeInput.Text:"",hint.Text);
    }
    void StartKeyboard(){
        if(target==IntPtr.Zero || keyboard!=IntPtr.Zero)return;
        callback=KeyHook;
        f8Down=GetAsyncKeyState(F8)<0;f8Captured=false;
        keyboard=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
        if(keyboard==IntPtr.Zero)throw new Win32Exception();
    }
    void StopKeyboard(){
        EndCompose();
        if(keyboard!=IntPtr.Zero){UnhookWindowsHookEx(keyboard);keyboard=IntPtr.Zero;}
        f8Down=false;f8Captured=false;
    }
    public bool IsComposing {get{return composer.Visibility==Visibility.Visible;}}
    public void ToggleCompose(){
        if(IsComposing || pausePending){EndCompose();return;}
        if(!IsVisible || target==IntPtr.Zero || Desktop.GetForegroundWindow()!=target)return;
        pausePending=true;editingChanged(true,++editRequest);
    }
    public void InputsReleased(int request){
        if(!pausePending || request!=editRequest)return;
        if(!IsVisible || Desktop.GetForegroundWindow()!=target){EndCompose();return;}
        pausePending=false;
        imeComposing=false;nativeInput.Clear();
        modelOutput.Visibility=phase.Visibility=metrics.Visibility=Visibility.Collapsed;
        Background=EditingSurface;composer.Visibility=Visibility.Visible;
        hint.Text="编辑时已暂停操作   ·   Enter 发送   ·   Shift+Enter 换行   ·   F8 / Esc 取消";
        Desktop.SetWindowLong(handle,-20,Desktop.GetWindowLong(handle,-20)&~(0x08000000|0x20));
        Position();UpdateLayout();
        FocusManager.SetFocusedElement(this,nativeInput);
        if(Desktop.TransferFocus(target,handle))FocusNativeEditor();
        else hint.Text="点击输入框开始输入   ·   Enter 发送   ·   F8 取消";
    }
    void FocusNativeEditor(){
        if(IsComposing && Desktop.GetForegroundWindow()==handle){nativeInput.Focus();Keyboard.Focus(nativeInput);}
    }
    void TrackComposition(object sender,TextCompositionEventArgs e){
        // Some IMEs start a session as soon as the editor gains focus, before any preedit text exists.
        imeComposing=!String.IsNullOrEmpty(e.TextComposition.CompositionText)
            || !String.IsNullOrEmpty(e.TextComposition.SystemCompositionText);
    }
    void NativeKeyDown(object sender,KeyEventArgs e){
        if(imeComposing || e.Key==Key.ImeProcessed || e.Key==Key.DeadCharProcessed)return;
        if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.None){
            e.Handled=true;if(!e.IsRepeat)SubmitNative();
        }else if(e.Key==Key.Escape){e.Handled=true;EndCompose();}
    }
    void SubmitNative(){
        var goal=nativeInput.Text.Trim();
        if(goal.Length==0)return;
        submit(goal);EndCompose();
    }
    public void EndCompose(){
        if(pausePending){pausePending=false;editingChanged(false,editRequest);return;}
        if(!IsComposing)return;
        bool restore=Desktop.GetForegroundWindow()==handle;
        imeComposing=false;
        FocusManager.SetFocusedElement(this,null);
        Desktop.SetWindowLong(handle,-20,Desktop.GetWindowLong(handle,-20)|0x08000000|0x20);
        Background=PassiveSurface;composer.Visibility=Visibility.Collapsed;
        modelOutput.Visibility=phase.Visibility=Visibility.Visible;hint.Text=ShortcutHint;
        if(restore)Desktop.TransferFocus(handle,target);
        editingChanged(false,editRequest);
        RefreshMetrics();
    }
    IntPtr KeyHook(int code,IntPtr msg,IntPtr data) {
        if(code<0 || keyboard==IntPtr.Zero || Marshal.ReadInt32(data)!=F8)
            return CallNextHookEx(IntPtr.Zero,code,msg,data);
        int flags=Marshal.ReadInt32(data,8);
        if((flags&0x10)!=0)return CallNextHookEx(IntPtr.Zero,code,msg,data);
        var foreground=Desktop.GetForegroundWindow();
        bool focused=foreground==target || (IsComposing && foreground==handle);
        bool down=(flags&0x80)==0;
        if(!focused)f8Captured=false;
        if(down && !f8Down){
            f8Captured=focused && GetAsyncKeyState(0x10)>=0 && GetAsyncKeyState(0x11)>=0 && (flags&0x20)==0
                && GetAsyncKeyState(0x5b)>=0 && GetAsyncKeyState(0x5c)>=0;
            if(f8Captured)ToggleCompose();
        }
        f8Down=down;
        if(f8Captured){if(!down)f8Captured=false;return new IntPtr(1);}
        return CallNextHookEx(IntPtr.Zero,code,msg,data);
    }
    delegate IntPtr HookFn(int code,IntPtr msg,IntPtr ptr);
    [DllImport("user32",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int type,HookFn cb,IntPtr module,int tid);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h,int code,IntPtr w,IntPtr l);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string s);
    [DllImport("user32")] static extern short GetAsyncKeyState(int k);
}
}

