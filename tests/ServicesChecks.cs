using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;

namespace Lumine {
internal static class ServicesChecks {
    static void Need(bool ok,string why){if(!ok)throw new Exception(why);}
    static string Hash(byte[] data){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();}
    sealed class FakeRelease : HttpMessageHandler {
        internal byte[] Bytes;internal string Digest,Tag="v1.0.1";internal bool Draft,Missing;
        internal int Assets;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
            string endpoint=request.RequestUri.AbsoluteUri;
            Need(request.Method==HttpMethod.Get && request.Headers.UserAgent.Count>0,"wrong update request");
            if(endpoint=="https://api.github.com/repos/fixture/launcher/releases/latest"){
                var data=new {draft=Draft,prerelease=false,tag_name=Tag,assets=new[]{new {name="Lumine2Launcher-Windows-x64.zip",size=Bytes.Length,digest=Digest}}};
                return Task.FromResult(new HttpResponseMessage(Missing?HttpStatusCode.NotFound:HttpStatusCode.OK){Content=new StringContent(Storage.Json.Serialize(data))});
            }
            Need(endpoint=="https://github.com/fixture/launcher/releases/download/"+Tag+"/Lumine2Launcher-Windows-x64.zip","asset origin or path changed");
            Assets++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(Bytes)});
        }
    }
    internal static void Update(string oldExe,string newerZip,string dir) {
        Directory.CreateDirectory(dir);
        byte[] package=File.ReadAllBytes(newerZip),bytes;
        using(var zip=new ZipArchive(new MemoryStream(package),ZipArchiveMode.Read))
        using(var input=zip.GetEntry("Lumine2Launcher/Lumine2Launcher.exe").Open())
        using(var buffer=new MemoryStream()){input.CopyTo(buffer);bytes=buffer.ToArray();}
        string hash=Hash(bytes);
        string packageDigest="sha256:"+Hash(package);
        var fake=new FakeRelease{Bytes=package,Digest=packageDigest};
        string data=Path.Combine(dir,"LumineData"),staging=Path.Combine(data,"update");
        using(var client=new HttpClient(fake)){
            var releases=new Updates("fixture/launcher",staging,client);
            Func<AvailableUpdate> check=()=>releases.Prepare(CancellationToken.None).GetAwaiter().GetResult();
            fake.Tag="v1.0.0";Need(check()==null,"same release");
            fake.Tag="v0.9.9";Need(check()==null,"downgrade");
            fake.Tag="v1.0.1-rc1";Need(check()==null,"prerelease");
            fake.Tag="v1.0.1";fake.Draft=true;Need(check()==null,"draft");
            fake.Draft=false;fake.Missing=true;Need(check()==null,"no published release");
            fake.Missing=false;fake.Digest="sha256:"+new string('0',64);
            bool rejected=false;try{check();}catch(InvalidDataException){rejected=true;}
            Need(rejected && !File.Exists(Path.Combine(staging,"launcher.next")),"bad bytes published");
            using(var malformed=new MemoryStream()){
                using(var zip=new ZipArchive(malformed,ZipArchiveMode.Create,true))zip.CreateEntry("Other/Lumine2Launcher.exe");
                fake.Bytes=malformed.ToArray();fake.Digest="sha256:"+Hash(fake.Bytes);
            }
            rejected=false;try{check();}catch(InvalidDataException){rejected=true;}
            Need(rejected && !File.Exists(Path.Combine(staging,"launcher.next")),"incorrect archive layout accepted");
            fake.Bytes=package;fake.Digest=packageDigest;fake.Tag="v1.0.2";rejected=false;
            try{check();}catch(InvalidDataException){rejected=true;}
            Need(rejected,"mislabeled binary");
            fake.Tag="v1.0.1";var update=check();int downloads=fake.Assets;
            Need(update.Version==new Version(1,0,1,0) && update.Digest==hash,"valid release");
            Need(check()!=null && fake.Assets==downloads,"cached verified release was downloaded again");
        }
        string target=Path.Combine(dir,"荧 Launcher.exe"),helper=Path.Combine(staging,"apply.exe");
        File.Copy(oldExe,target);File.Copy(oldExe,helper);
        string marker=Path.Combine(data,"fixture-model");File.WriteAllText(marker,"preserved");
        using(var owner=Process.Start(new ProcessStartInfo(target){UseShellExecute=false,WorkingDirectory=dir})){
            try{
                Need(owner.WaitForInputIdle(12000),"owner not ready");
                var args="--apply-update "+owner.Id+" "+Child.Quote(Path.GetFileName(target))+" 1.0.1 "+hash+" 0";
                using(var worker=Process.Start(new ProcessStartInfo(helper,args){UseShellExecute=false,CreateNoWindow=true})){
                    Thread.Sleep(350);
                    Need(!worker.HasExited && Hash(File.ReadAllBytes(target))!=hash,"live executable changed");
                    owner.Refresh();Need(owner.CloseMainWindow() && owner.WaitForExit(8000),"fixture did not close");
                    Need(worker.WaitForExit(15000) && worker.ExitCode==0,"native update helper failed");
                }
            } finally{if(!owner.HasExited)owner.Kill();}
        }
        Need(Hash(File.ReadAllBytes(target))==hash,"replacement mismatch");
        Need(Hash(File.ReadAllBytes(Path.Combine(staging,"previous.exe")))==Hash(File.ReadAllBytes(oldExe)),"previous executable missing");
        Need(File.ReadAllText(marker)=="preserved" && File.Exists(Path.Combine(data,"settings.json")),"portable data lost");
        string restartDir=Path.Combine(dir,"restart"),restartStage=Path.Combine(restartDir,"LumineData","update");
        Directory.CreateDirectory(restartStage);
        string restartExe=Path.Combine(restartDir,"Lumine2Launcher.exe");
        File.Copy(Assembly.GetExecutingAssembly().Location,restartExe);
        File.WriteAllBytes(Path.Combine(restartStage,"launcher.next"),bytes);
        using(var initiate=Process.Start(new ProcessStartInfo(restartExe,"handoff "+hash){UseShellExecute=false,CreateNoWindow=true})){
            Need(initiate.WaitForExit(8000) && initiate.ExitCode==0,"handoff start");
        }
        bool launched=false;
        for(int attempt=0;attempt<120 && !launched;attempt++){
            foreach(var app in Process.GetProcessesByName("Lumine2Launcher")){
                using(app){
                    try{
                        if(app.MainWindowHandle==IntPtr.Zero || !String.Equals(app.MainModule.FileName,restartExe,StringComparison.OrdinalIgnoreCase))continue;
                        Need(Hash(File.ReadAllBytes(restartExe))==hash,"restarted executable version");
                        launched=app.CloseMainWindow() && app.WaitForExit(6000);
                    }catch(InvalidOperationException){}
                }
            }
            if(!launched)Thread.Sleep(100);
        }
        Need(launched,"new version was not relaunched");
        Console.WriteLine("PASS stable release, digest, inner version, staging reuse, closed-process replacement and backup");
        Console.WriteLine("PASS handoff and restart into actual version 1.0.1");
    }
    sealed class OfflineServer : HttpMessageHandler {
        internal readonly TaskCompletionSource<bool> Connected=new TaskCompletionSource<bool>();
        internal int Attempts;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            if(Interlocked.Increment(ref Attempts)==1){
                Connected.TrySetResult(true);
                await Task.Delay(Timeout.Infinite,token).ConfigureAwait(false);
            }
            throw new HttpRequestException("offline");
        }
    }
    internal static void Events(string root){
        var usage=new Telemetry(new Services{applicationId="local-fixture",serverUrl=root},true);
        usage.Screen("History");usage.Start();usage.Start();
        usage.Screen("Console");usage.Screen("Console");usage.Screen("not-a-screen");
        foreach(Usage item in Enum.GetValues(typeof(Usage)))usage.Event(item);
        usage.Api("POST","/v1/chat/completions",200,32);
        usage.Api("GET","/private-path?token=test-secret",200,1);
        using(var source=new CancellationTokenSource())
        using(var cancelled=new ApiCall(usage,"/health",source.Token))source.Cancel();
        var fault=new InvalidOperationException("private content: test-secret");
        usage.Error(fault,true);usage.Error(fault,true);
        Need(usage.Flush().Wait(10000),"telemetry did not flush");
        usage.SetEnabled(false);usage.Screen("Library");usage.Event(Usage.GameStarted);
        Need(usage.Flush().Wait(1000),"disabled telemetry");
        var absent=new Telemetry(new Services(),true);Need(!absent.Configured,"missing configuration");
        absent.Start();Need(absent.Flush().IsCompleted,"unconfigured telemetry attempted a request");
        var offline=new OfflineServer();
        using(var client=new HttpClient(offline)){
            var slow=new Telemetry(new Services{applicationId="local-fixture",serverUrl=root},true,client);
            slow.Start();var pending=slow.Flush();
            Need(offline.Connected.Task.Wait(1500) && !pending.IsCompleted,"no in-flight test request");
            slow.Screen("History");slow.Event(Usage.GameStarted);
            slow.SetEnabled(false);
            Need(pending.Wait(2000),"opt-out left a blocked telemetry request");
            slow.SetEnabled(true);slow.Start();slow.Screen("Library");
            Need(slow.Flush().Wait(2000) && offline.Attempts==2,"offline reporting affected re-enable or flush");
        }
    }
    sealed class ScreenReceipt : HttpClientHandler {
        internal readonly TaskCompletionSource<int> Received=new TaskCompletionSource<int>();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            var batch=await request.Content.ReadAsStringAsync().ConfigureAwait(false);
            var response=await base.SendAsync(request,token).ConfigureAwait(false);
            if(batch.Contains("\"screen\":\"/console\""))Received.TrySetResult((int)response.StatusCode);
            return response;
        }
    }
    // Explicit online check. Opens the real UI and records only the HTTP status of its screen view.
    internal static void OnlineScreen(){
        var config=Services.Embedded();var settings=Settings.Load();
        Need(settings.usageStatistics!=false,"Tracking is disabled in this copy");
        var transport=new ScreenReceipt{AllowAutoRedirect=false,UseCookies=false};
        using(var http=new HttpClient(transport){Timeout=TimeSpan.FromSeconds(8)}){
            var telemetry=new Telemetry(config,true,http);
            Need(telemetry.Configured,"No embedded Tianji destination");
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
            Window window;using(var stream=Storage.Resource("Main.xaml"))window=(Window)XamlReader.Load(stream);
            telemetry.Start();
            var owner=new Launcher(window,settings,config,telemetry);
            window.ContentRendered+=async delegate{
                await Task.WhenAny(transport.Received.Task,Task.Delay(12000));
                window.Close();
            };
            app.Run(window);GC.KeepAlive(owner);
            Need(transport.Received.Task.IsCompleted,"No HTTP receipt for the actual console view");
            int status=transport.Received.Task.Result;
            Console.WriteLine("Tianji console screen HTTP "+status);
            Need(status>=200 && status<300,"Tianji rejected the batch");
        }
    }
}
}
