using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Lumine {
internal sealed class Hud : Window {
    readonly TextBlock phase,reason,action,heading,editor,hint,metrics,previousGoal;
    readonly Border composer;
    readonly StackPanel modelOutput;
    readonly StringBuilder draft=new StringBuilder();
    IntPtr handle,keyboard,target;
    HookFn callback;
    readonly Action<string> submit;
    readonly Action emergency;
    readonly bool[] held=new bool[256];
    readonly Pinyin pinyin=new Pinyin();
    bool chinese=true;
    readonly byte[] keyState=new byte[256];
    readonly DispatcherTimer anchor;
    bool allSelected;
    bool showFps,showFrameTime,showInference;
    int inferenceMs=-1,gamePid;
    GameFrames frames;
    int lastX=Int32.MinValue,lastY=Int32.MinValue;
    static SolidColorBrush B(string color){return (SolidColorBrush)new BrushConverter().ConvertFromString(color);}
    static TextBlock Label(string text,int size,string color,bool bold=false) {
        return new TextBlock{Text=text,FontSize=size,Foreground=B(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,2),TextTrimming=TextTrimming.CharacterEllipsis};
    }
    public Hud(Action<string> send,Action stop) {
        submit=send;emergency=stop;
        Title="Lumine 2 · 运行悬浮层";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;ShowInTaskbar=false;Topmost=true;Width=322;SizeToContent=SizeToContent.Height;
        FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");Background=B("#1E2854");
        var stack=new StackPanel{Margin=new Thickness(17,12,17,12)};
        var top=new DockPanel();var lamp=new Border{Width=7,Height=7,CornerRadius=new CornerRadius(4),Background=B("#FFCF63"),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        top.Children.Add(lamp);top.Children.Add(Label("Lumine 2",13,"#FFDA80",true));stack.Children.Add(top);
        phase=Label("连接模型",16,"#F0F4FA",true);stack.Children.Add(phase);
        metrics=Label("",12,"#FFDA80");metrics.Visibility=Visibility.Collapsed;stack.Children.Add(metrics);
        modelOutput=new StackPanel();stack.Children.Add(modelOutput);
        heading=Label("最近的模型思考",10,"#A4AEC0");heading.Margin=new Thickness(0,8,0,0);modelOutput.Children.Add(heading);
        reason=Label("等待模型输出…",13,"#DCE2EC");reason.MaxHeight=82;modelOutput.Children.Add(reason);
        action=Label("",11,"#8DADBA");modelOutput.Children.Add(action);
        composer=new Border{Margin=new Thickness(0,9,0,2),Background=B("#202F40"),CornerRadius=new CornerRadius(5),Padding=new Thickness(9),Visibility=Visibility.Collapsed};
        var editPanel=new StackPanel();composer.Child=editPanel;
        editPanel.Children.Add(Label("修改游戏目标",16,"#FFDA80",true));
        previousGoal=Label("",12,"#B7C5D6");previousGoal.MaxHeight=49;editPanel.Children.Add(previousGoal);
        editor=Label("",15,"#F3F8FA");editor.MaxHeight=110;editPanel.Children.Add(editor);stack.Children.Add(composer);
        hint=Label("Ctrl+Alt+Space 更改目标   ·   Ctrl+F12 停止",10,"#9BAAC0");stack.Children.Add(hint);
        Content=new Border{BorderBrush=B("#38515A"),BorderThickness=new Thickness(1),Child=stack};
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
        IsVisibleChanged+=delegate{if(IsVisible){lastX=Int32.MinValue;Position();anchor.Start();}else anchor.Stop();UpdateSampler();};
        Closed+=delegate{EndCompose();anchor.Stop();StopSampler();};
    }
    IntPtr Hook(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled) {
        if(msg==0x21){handled=true;return new IntPtr(3);}
        if(msg==0x84){handled=true;return new IntPtr(-1);}
        return IntPtr.Zero;
    }
    public void Attach(IntPtr hwnd,bool useChinese=true,int pid=0){
        StopSampler();target=hwnd;gamePid=pid;chinese=useChinese;inferenceMs=-1;SetGoal("");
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
        metrics.Text=String.Join("   ·   ",items);metrics.Visibility=items.Count>0?Visibility.Visible:Visibility.Collapsed;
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
            if(Desktop.GetForegroundWindow()!=target || !GetClientRect(target,out bounds) || !ClientToScreen(target,ref origin)){
                if(IsComposing)EndCompose();Opacity=0;return;
            }
            area=System.Drawing.Rectangle.Intersect(area,new System.Drawing.Rectangle(origin.x,origin.y,bounds.right,bounds.bottom));
            if(area.Width<50||area.Height<50){Opacity=0;return;}
        }
        Opacity=1;
        double desired=Math.Min(IsComposing?470:322,Math.Max(48,area.Width/scale-16));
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
    public void Result(string thought,string keys,int ms){
        if(!String.IsNullOrWhiteSpace(thought)) reason.Text=thought;
        action.Text=keys;inferenceMs=ms;RefreshMetrics();
    }
    public void ResetThought(){reason.Text="等待新目标的模型输出…";action.Text="";inferenceMs=-1;RefreshMetrics();}
    public bool IsComposing {get{return keyboard!=IntPtr.Zero;}}
    public void ToggleCompose(){
        if(IsComposing){EndCompose();return;}
        if(target==IntPtr.Zero || Desktop.GetForegroundWindow()!=target) return;
        callback=KeyHook;
        keyboard=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
        if(keyboard==IntPtr.Zero) throw new Win32Exception();
        draft.Clear();pinyin.Clear();Array.Clear(held,0,held.Length);Array.Clear(keyState,0,keyState.Length);allSelected=false;
        modelOutput.Visibility=Visibility.Collapsed;composer.Visibility=Visibility.Visible;
        DrawDraft();Position();
    }
    void DrawDraft(){
        var reading=pinyin.Preview();
        editor.Text=(draft.Length==0 && reading.Length==0?"输入新目标…":draft.ToString()+"▏")+
            (reading.Length==0?"":"\n"+reading);
        hint.Text=reading.Length!=0?"空格或 1–5 选字   ← → 翻页   Enter 发送":
            (chinese?"拼音":"English")+"  ·  Tab 切换   Ctrl+V 粘贴   Enter 发送   Esc 取消";
        editor.Foreground=B(allSelected?"#77E1C6":"#F3F8FA");
    }
    public void EndCompose(){
        if(keyboard!=IntPtr.Zero) {UnhookWindowsHookEx(keyboard);keyboard=IntPtr.Zero;}
        modelOutput.Visibility=Visibility.Visible;composer.Visibility=Visibility.Collapsed;hint.Text="Ctrl+Alt+Space 更改目标   ·   Ctrl+F12 停止";
    }
    void Append(string s){
        if(String.IsNullOrEmpty(s))return;
        if(allSelected) draft.Clear();allSelected=false;
        s=s.Replace("\r"," ").Replace("\n"," ");int remaining=2048-draft.Length;
        draft.Append(s.Substring(0,Math.Min(s.Length,remaining)));DrawDraft();
    }
    IntPtr KeyHook(int code,IntPtr msg,IntPtr data) {
        if(code<0 || !IsComposing)return CallNextHookEx(IntPtr.Zero,code,msg,data);
        int flags=Marshal.ReadInt32(data,8),key=Marshal.ReadInt32(data);
        // Leave all model-generated inputs in the game's input stream.
        if((flags&0x10)!=0 || key<0 || key>255)return CallNextHookEx(IntPtr.Zero,code,msg,data);
        if(Desktop.GetForegroundWindow()!=target) {EndCompose();return CallNextHookEx(IntPtr.Zero,code,msg,data);}
        bool down=(flags&0x80)==0;
        bool captured=held[key];
        held[key]=down;keyState[key]=(byte)(down?128:0);
        if(!down && !captured)return CallNextHookEx(IntPtr.Zero,code,msg,data);
        bool ctrl=held[0x11]||held[0xa2]||held[0xa3];
        bool shift=held[0x10]||held[0xa0]||held[0xa1];
        keyState[16]=(byte)(shift?128:0);keyState[17]=(byte)(ctrl?128:0);keyState[20]=(byte)(GetKeyState(20)&1);
        if(down) {
            if(ctrl && key==0x7b){EndCompose();Dispatcher.BeginInvoke(emergency);}
            else if(key==0x1b){if(pinyin.Letters.Length>0){pinyin.Clear();DrawDraft();}else EndCompose();}
            else if(key==9){pinyin.Clear();chinese=!chinese;DrawDraft();}
            else if(key==0x0d){
                if(pinyin.Letters.Length>0){string spelling=pinyin.Letters;Append(pinyin.Select(0)??spelling);pinyin.Clear();}
                var s=draft.ToString().Trim();
                if(s.Length!=0){EndCompose();Dispatcher.BeginInvoke(new Action(delegate{submit(s);}));}
            } else if(key==8){
                if(pinyin.Letters.Length>0)pinyin.Back();
                else if(allSelected)draft.Clear();
                else if(draft.Length>0){int n=draft.Length;int count=n>=2&&Char.IsSurrogatePair(draft[n-2],draft[n-1])?2:1;draft.Length-=count;}
                allSelected=false;DrawDraft();
            } else if(ctrl && key==0x41){allSelected=true;DrawDraft();}
            else if(ctrl && key==0x56){
                Dispatcher.BeginInvoke(new Action(delegate{try{if(IsComposing && Clipboard.ContainsText())Append(Clipboard.GetText());}catch(ExternalException){}}));
            } else if(!ctrl && chinese && key>=65 && key<=90){
                pinyin.Add((char)('a'+key-65));DrawDraft();
            } else if(!ctrl && chinese && pinyin.Letters.Length>0 && (key==32 || (key>=49 && key<=53))){
                Append(pinyin.Select(key==32?0:key-49));DrawDraft();
            } else if(!ctrl && chinese && pinyin.Letters.Length>0 && (key==37 || key==39)){
                pinyin.Next(key==37?-1:1);DrawDraft();
            } else if(!ctrl){
                var s=new StringBuilder(16);int pid;
                var layout=GetKeyboardLayout(GetWindowThreadProcessId(target,out pid));
                int n=ToUnicodeEx((uint)key,(uint)Marshal.ReadInt32(data,4),keyState,s,s.Capacity,0,layout);
                if(n>0 && s.Length>0 && !Char.IsControl(s[0])) Append(s.ToString());
            }
        }
        return new IntPtr(1);
    }
    delegate IntPtr HookFn(int code,IntPtr msg,IntPtr ptr);
    [DllImport("user32",SetLastError=true)] static extern IntPtr SetWindowsHookEx(int type,HookFn cb,IntPtr module,int tid);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h,int code,IntPtr w,IntPtr l);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string s);
    [DllImport("user32")] static extern short GetKeyState(int k);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32")] static extern IntPtr GetKeyboardLayout(uint id);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int ToUnicodeEx(uint code,uint scan,byte[] state,StringBuilder s,int max,uint f,IntPtr layout);
}
}

