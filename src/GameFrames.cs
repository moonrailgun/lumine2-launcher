using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Lumine {
// Each swap chain has its own clock. Mixing their frames would inflate FPS.
internal sealed class PresentSamples {
    readonly Dictionary<string,Queue<double>> chains=new Dictionary<string,Queue<double>>();
    readonly int pid;
    int columns,processColumn,chainColumn,timeColumn;
    double latest;
    public PresentSamples(int processId){pid=processId;}
    public bool Read(string line){
        var cells=line.Split(',');
        if(cells[0]=="Application"){
            chains.Clear();latest=0;
            processColumn=Array.IndexOf(cells,"ProcessID");chainColumn=Array.IndexOf(cells,"SwapChainAddress");
            timeColumn=Array.IndexOf(cells,"TimeInSeconds");
            columns=Math.Min(processColumn,Math.Min(chainColumn,timeColumn))>0?cells.Length:0;
            return false;
        }
        int delta=cells.Length-columns,id;double time;
        if(columns==0||delta<0||!Int32.TryParse(cells[delta+processColumn],out id)||id!=pid||
            !Double.TryParse(cells[delta+timeColumn],NumberStyles.Float,CultureInfo.InvariantCulture,out time)||
            Double.IsNaN(time)||Double.IsInfinity(time)||time<0)return false;
        Queue<double> window;
        string chain=cells[delta+chainColumn];
        if(!chains.TryGetValue(chain,out window)){window=new Queue<double>();chains.Add(chain,window);}
        latest=Math.Max(latest,time);
        while(window.Count>0 && window.Peek()<latest-2)window.Dequeue();
        window.Enqueue(time);return true;
    }
    public double FrameMs(){
        Queue<double> best=null;
        foreach(var window in chains.Values){
            while(window.Count>0 && window.Peek()<latest-2)window.Dequeue();
            if(window.Count>=2 && (best==null||window.Count>best.Count))best=window;
        }
        return best==null?0:1000*(best.Last()-best.Peek())/(best.Count-1);
    }
}

internal sealed class GameFrames : IDisposable {
    const string Hash="364e5d98d4d134bd54dd25c22ed2ca2f4883f8bc3ed6502bee0c151e3436d30c";
    readonly string session="LumineFPS-"+Guid.NewGuid().ToString("N");
    readonly object gate=new object();
    readonly CancellationTokenSource stop=new CancellationTokenSource();
    readonly PresentSamples samples;
    readonly Stopwatch freshness=new Stopwatch();
    bool unavailable;
    public GameFrames(int pid){
        samples=new PresentSamples(pid);
        Task.Run(()=>Run(pid));
    }
    public double Read(out bool failed){
        lock(gate){failed=unavailable;return freshness.IsRunning&&freshness.ElapsedMilliseconds<3000?samples.FrameMs():0;}
    }
    public void Dispose(){lock(gate){if(!finished)stop.Cancel();}}
    bool finished;
    static bool Verified(string file){
        if(!File.Exists(file))return false;
        using(var stream=File.OpenRead(file))using(var hash=SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").Equals(Hash,StringComparison.OrdinalIgnoreCase);
    }
    static string Binary(){
        string dir=Path.Combine(Storage.Data,"tools","PresentMon");
        Directory.CreateDirectory(dir);
        string exe=Path.Combine(dir,"PresentMon-2.3.1-x64.exe");
        if(Verified(exe))return exe;
        string temp=exe+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var packed=Storage.Resource("presentmon-2.3.1-x64.gz"))
            using(var content=new GZipStream(packed,CompressionMode.Decompress))using(var f=File.Create(temp))content.CopyTo(f);
            if(!Verified(temp))throw new InvalidDataException("PresentMon checksum mismatch");
            try{if(File.Exists(exe))File.Replace(temp,exe,null);else File.Move(temp,exe);}
            catch(IOException){if(!Verified(exe))throw;}
        }finally{if(File.Exists(temp))File.Delete(temp);}
        return exe;
    }
    static ProcessStartInfo StartInfo(string exe,string args){
        return new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true};
    }
    void Run(int pid){
        try{
            string exe=Binary();
            while(!stop.IsCancellationRequested){
                // The finite trace also expires if the launcher exits unexpectedly.
                var info=StartInfo(exe,"--process_id "+pid+" --session_name "+session+
                    " --v1_metrics --no_track_input --no_track_gpu --output_stdout --no_console_stats"+
                    " --timed 60 --terminate_after_timed --terminate_on_proc_exit");
                info.RedirectStandardOutput=true;info.RedirectStandardError=true;
                using(var capture=new Process{StartInfo=info}){
                    capture.OutputDataReceived+=delegate(object sender,DataReceivedEventArgs e){
                        if(e.Data!=null)lock(gate){if(samples.Read(e.Data))freshness.Restart();}
                    };
                    capture.Start();capture.BeginOutputReadLine();capture.BeginErrorReadLine();
                    var life=Stopwatch.StartNew();
                    while(!capture.WaitForExit(200) && !stop.IsCancellationRequested){}
                    if(!capture.HasExited){
                        using(var end=Process.Start(StartInfo(exe,"--session_name "+session+" --terminate_existing_session")))
                            end.WaitForExit(2500);
                        if(!capture.WaitForExit(1500))capture.Kill();
                    }
                    capture.WaitForExit();
                    if(stop.IsCancellationRequested)return;
                    if(capture.ExitCode!=0||life.Elapsed.TotalSeconds<55)break;
                }
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.ComponentModel.Win32Exception){}
        catch(InvalidOperationException){}catch(CryptographicException){}
        finally{lock(gate){unavailable=true;finished=true;freshness.Reset();stop.Dispose();}}
    }
}
}
