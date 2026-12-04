using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenRecorderLib;

namespace Lumine {
internal interface IGameRecording : IDisposable {
    Task<string> Completion {get;}
    void Stop();
    void UpdateOverlay(Hud hud);
}

internal static class Recordings {
    static Assembly library;
    static Recordings(){
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>library!=null && e.Name==library.FullName?library:null;
    }
    public static string DirectoryPath {get{return Path.Combine(Storage.Data,"recordings");}}
    const string Hash="D660E624125E065C652EF606D3AAE731A2AB4FF09EABAAD040BBEB629AB0DB58";
    static bool Verified(string file){
        if(!File.Exists(file))return false;
        using(var input=File.OpenRead(file))using(var hash=SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(input)).Replace("-","")==Hash;
    }
    public static IGameRecording Start(Target target,int fps,int mbps,string file){
        if(!Desktop.BelongsTo(target.Handle,target.Pid))throw new InvalidOperationException("目标窗口已关闭，请重新选择。");
        int osBuild;
        if(Int32.TryParse(Convert.ToString(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber",null)),out osBuild) && osBuild<20348)
            throw new NotSupportedException("按游戏进程录音需要 Windows 11 或 Windows 内部版本 20348 及以上。");
        string folder=Path.Combine(Storage.Data,"tools","ScreenRecorderLib-7.0.1-cqp1");
        Directory.CreateDirectory(folder);
        string dll=Path.Combine(folder,"ScreenRecorderLib.dll");
        if(!Verified(dll)){
            string temp=dll+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var packed=Storage.Resource("screenrecorderlib-7.0.1-x64.gz"))
                using(var src=new GZipStream(packed,CompressionMode.Decompress))using(var dst=File.Create(temp))src.CopyTo(dst);
                if(!Verified(temp))throw new InvalidDataException("录像组件校验失败。");
                if(File.Exists(dll))File.Replace(temp,dll,null);else File.Move(temp,dll);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        try { library=Assembly.LoadFrom(dll);return Create(target,fps,mbps,file); }
        catch(FileNotFoundException ex){throw new InvalidOperationException("无法加载录像组件。请检查 x64 Visual C++ 运行库和 Windows 媒体功能。",ex);}
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static IGameRecording Create(Target target,int fps,int mbps,string file){return new GameRecording(target,fps,mbps,file);}
}

internal sealed class GameRecording : IGameRecording {
    readonly Target target;
    readonly Recorder encoder;
    readonly ImageOverlay overlay;
    readonly TaskCompletionSource<string> completed=new TaskCompletionSource<string>();
    string lastState="";
    System.Drawing.Rectangle lastArea;
    bool stopping;
    public Task<string> Completion {get{return completed.Task;}}

    public GameRecording(Target window,int fps,int mbps,string path){
        target=window;
        var bounds=Desktop.Bounds(window.Handle);
        if(bounds.Width<2 || bounds.Height<2)throw new InvalidOperationException("请先恢复游戏窗口。");
        double scale=Math.Min(1,Math.Min(1920.0/bounds.Width,1080.0/bounds.Height));
        var opt=RecorderOptions.Default;
        opt.OutputOptions.OutputFrameSize=new ScreenSize(Math.Max(2,2*(int)(bounds.Width*scale/2)),Math.Max(2,2*(int)(bounds.Height*scale/2)));
        opt.SourceOptions.RecordingSources.Add(new WindowRecordingSource(window.Handle){IsCursorCaptureEnabled=false,IsBorderRequired=false});
        opt.VideoEncoderOptions.Encoder=new H264VideoEncoder{
            BitrateMode=mbps==0?H264BitrateControlMode.Quality:H264BitrateControlMode.CBR,
            EncoderProfile=H264Profile.High,FixedQP=mbps==0?(uint?)23:null};
        opt.VideoEncoderOptions.Framerate=fps;
        if(mbps>0)opt.VideoEncoderOptions.Bitrate=checked(mbps*1000000);
        opt.VideoEncoderOptions.IsFixedFramerate=true;opt.VideoEncoderOptions.IsHardwareEncodingEnabled=true;
        opt.VideoEncoderOptions.IsFragmentedMp4Enabled=true;opt.VideoEncoderOptions.IsMp4FastStartEnabled=false;
        opt.MouseOptions.IsMousePointerEnabled=false;
        opt.AudioOptions.IsAudioEnabled=true;opt.AudioOptions.Channels=AudioChannels.Stereo;opt.AudioOptions.Bitrate=AudioBitrate.bitrate_192kbps;
        opt.AudioOptions.AudioSources.Add(new ProcessAudioSource(window.Pid));
        double dpi=Math.Max(1,Desktop.GetDpiForWindow(target.Handle)/96.0);
        var badge=Hud.RecordingImage(null,Math.Min(240,Math.Max(40,bounds.Width/dpi-24)),dpi);
        overlay=new ImageOverlay(EncodePng(badge)){AnchorPoint=Anchor.TopRight,Offset=new ScreenSize(12,12)};
        opt.OverlayOptions.Overlays.Add(overlay);
        encoder=Recorder.CreateRecorder(opt);
        encoder.OnRecordingComplete+=delegate{completed.TrySetResult(null);};
        encoder.OnRecordingFailed+=(s,e)=>completed.TrySetResult(e.Error);
        try{encoder.Record(path);}catch{encoder.Dispose();throw;}
    }
    static MemoryStream EncodePng(BitmapSource image){
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        var stream=new MemoryStream();png.Save(stream);stream.Position=0;return stream;
    }
    public void UpdateOverlay(Hud hud){
        if(stopping || Completion.IsCompleted || encoder.Status!=RecorderStatus.Recording)return;
        bool live=hud.TracksRecordingTarget(target.Handle);
        bool editing=live && hud.IsComposing;
        var area=Desktop.Bounds(target.Handle);
        double dpi=Math.Max(1,Desktop.GetDpiForWindow(target.Handle)/96.0);
        string state=(live?hud.RecordingContent():"手动录制")+dpi;
        if(area.Width<2 || area.Height<2 || (lastState==state && lastArea.Size==area.Size))return;
        double width=Math.Min(editing?740:live?410:240,Math.Max(40,area.Width/dpi-24));
        var image=Hud.RecordingImage(live?hud:null,width,dpi);
        overlay.SourceStream=EncodePng(image);overlay.Size=new ScreenSize(image.PixelWidth,image.PixelHeight);
        overlay.AnchorPoint=editing?Anchor.BottomLeft:Anchor.TopRight;
        int pad=(int)Math.Round(12*dpi);
        overlay.Offset=editing?new ScreenSize(Math.Max(0,(area.Width-image.PixelWidth)/2),Math.Min((int)(96*dpi),area.Height/7)):new ScreenSize(pad,pad);
        if(encoder.GetDynamicOptionsBuilder().SetUpdatedOverlay(overlay).Apply()){lastState=state;lastArea=area;}
    }
    public void Stop(){if(stopping || Completion.IsCompleted)return;stopping=true;encoder.Stop();}
    public void Dispose(){encoder.Dispose();}
}
}
