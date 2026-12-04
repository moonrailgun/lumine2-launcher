using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Lumine {
internal sealed partial class Launcher {
    IGameRecording recording;
    Target recordingTarget;
    string recordingRelativePath;
    bool savingRecording,sessionRecording,closeAfterRecording;
    readonly Stopwatch recordingClock=new Stopwatch();
    readonly DispatcherTimer recordingTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(450)};

    sealed class RecordingQuality {
        public int Mbps {get;private set;}
        public RecordingQuality(int mbps){Mbps=mbps;}
        public override string ToString(){return Mbps==0?"OBS · CQP 23":"固定 "+Mbps+" Mbps";}
    }

    void ConfigureRecording(){
        var auto=Get<CheckBox>("AutoRecord");
        var bitrate=Get<ComboBox>("RecordingBitrate");var fps=Get<ComboBox>("RecordingFps");
        auto.IsChecked=settings.autoRecord;
        bitrate.SelectedValuePath="Mbps";
        bitrate.ItemsSource=Array.ConvertAll(new[]{0,8,16,24,40},mbps=>new RecordingQuality(mbps));
        bitrate.SelectedValue=settings.recordingMbps;
        fps.ItemsSource=new[]{30,60};fps.SelectedItem=settings.recordingFps;
        Action save=delegate{
            settings.autoRecord=auto.IsChecked==true;
            if(bitrate.SelectedValue==null || fps.SelectedItem==null)return;
            settings.recordingMbps=(int)bitrate.SelectedValue;settings.recordingFps=(int)fps.SelectedItem;
            UpdateRecordingEstimate();try{settings.Save();}catch(Exception ex){Trace(ex.Message);}
        };
        auto.Checked+=delegate{save();};auto.Unchecked+=delegate{save();};
        bitrate.SelectionChanged+=delegate{save();};fps.SelectionChanged+=delegate{save();};UpdateRecordingEstimate();
        Click("RecordGame",delegate{
            if(recording!=null){StopRecording();return;}
            var target=Get<ComboBox>("TargetWindow").SelectedItem as Target;
            if(target!=null)StartRecording(target,false);
        });
        Get<ComboBox>("TargetWindow").SelectionChanged+=delegate{RefreshRecordingControls();};
        Click("OpenRecordings",delegate{
            try{Directory.CreateDirectory(Recordings.DirectoryPath);Process.Start(new ProcessStartInfo(Recordings.DirectoryPath){UseShellExecute=true});}
            catch(Exception ex){Trace(ex.Message);Text("RecordingState",ex.Message);}
        });
        recordingTimer.Tick+=delegate{
            if(recording==null||savingRecording)return;
            try{
                if(!Desktop.BelongsTo(recordingTarget.Handle,recordingTarget.Pid)){StopRecording();return;}
                if(new DriveInfo(Path.GetPathRoot(Recordings.DirectoryPath)).AvailableFreeSpace<64L*1024*1024){
                    Trace("磁盘空间不足，正在保存录像");StopRecording();return;
                }
                recording.UpdateOverlay(hud);
                Text("RecordingState",String.Format("录制中  {0:00}:{1:00}",(int)recordingClock.Elapsed.TotalMinutes,recordingClock.Elapsed.Seconds));
            }catch(Exception ex){Trace("录制 · "+ex.Message);StopRecording();}
        };
    }
    void UpdateRecordingEstimate(){
        string size=settings.recordingMbps==0?"恒定量化 · 文件大小随画面复杂度变化":
            String.Format("每分钟预计 {0:0} MB",(settings.recordingMbps+.192)*60/8);
        Text("RecordingEstimate","H.264 · 最高 1080p · AAC 192 kbps · "+size);
    }
    void RefreshRecordingControls(){
        var b=Btn("RecordGame");
        b.Content=savingRecording?"正在保存…":recording==null?"开始录制":"停止录制";
        b.IsEnabled=!savingRecording && (recording!=null || Get<ComboBox>("TargetWindow").SelectedItem is Target);
        Get<ComboBox>("RecordingBitrate").IsEnabled=Get<ComboBox>("RecordingFps").IsEnabled=recording==null;
    }
    void StopRecording(){
        if(recording==null || savingRecording)return;
        savingRecording=true;recordingTimer.Stop();Text("RecordingState","正在写入 MP4");Refresh();
        recording.Stop();
    }
    async void StartRecording(Target target,bool automatic){
        if(recording!=null)return;
        IGameRecording owned=null;
        try{
            Directory.CreateDirectory(Recordings.DirectoryPath);
            if(new DriveInfo(Path.GetPathRoot(Recordings.DirectoryPath)).AvailableFreeSpace<128L*1024*1024)throw new IOException("录像目录可用空间不足 128 MB。");
            string stem=DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss")+"_"+Guid.NewGuid().ToString("N").Substring(0,6);
            string file=Path.Combine(Recordings.DirectoryPath,stem+".mp4"),working=Path.ChangeExtension(file,"recording.mp4");
            owned=Recordings.Start(target,settings.recordingFps,settings.recordingMbps,working);
            recordingRelativePath=Path.Combine("recordings",Path.GetFileName(file));
            if(worker!=null)worker.Send(new{cmd="recording",file=recordingRelativePath});
            recording=owned;recordingTarget=target;sessionRecording=automatic;savingRecording=false;
            hud.SetRecording(true);
            recordingClock.Restart();recordingTimer.Start();Text("RecordingState","正在启动录制");Refresh();
            Trace("录制 · "+target.Title+" · "+settings.recordingFps+" fps · "+(settings.recordingMbps==0?"CQP 23":settings.recordingMbps+" Mbps"));
            string error=await owned.Completion;
            recordingTimer.Stop();owned.Dispose();owned=null;
            if(error!=null)throw new IOException(error);
            if(!File.Exists(working)||new FileInfo(working).Length==0)throw new IOException("编码器没有生成视频。");
            File.Move(working,file);Text("RecordingState","录像已保存");Trace("录像已保存 · "+file);
        }catch(Exception ex){Text("RecordingState","录制失败 · "+ex.Message);Trace("录制失败 · "+ex.Message);}
        finally{
            recordingTimer.Stop();recordingClock.Stop();if(owned!=null)owned.Dispose();
            recording=null;recordingTarget=null;recordingRelativePath=null;savingRecording=false;sessionRecording=false;hud.SetRecording(false);Refresh();
            if(closeAfterRecording){closeAfterRecording=false;main.Close();}
        }
    }
}
}
