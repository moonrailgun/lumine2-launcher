using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Lumine {
internal sealed class Services {
    public string repository { get; set; }
    public string applicationId { get; set; }
    public string serverUrl { get; set; }
    public static Services Embedded() { return Storage.Json.Deserialize<Services>(Storage.ReadResource("services.json")); }
    public static readonly Version Current=Assembly.GetExecutingAssembly().GetName().Version;
    public static string VersionText { get { return Current.ToString(3); } }
}
internal sealed class AvailableUpdate {
    public Version Version;
    public string Digest,File;
}
internal sealed class ReleaseInfo {
    public string tag_name {get;set;}
    public bool prerelease {get;set;}
    public bool draft {get;set;}
    public ReleaseAsset[] assets {get;set;}
}
internal sealed class ReleaseAsset {
    public string name {get;set;}
    public string digest {get;set;}
    public long size {get;set;}
}
internal sealed class Updates {
    const string Asset="Lumine2Launcher-Windows-x64.zip";
    const string LauncherEntry="Lumine2Launcher/Lumine2Launcher.exe";
    const long Limit=64*1024*1024;
    readonly string repo,folder;
    readonly HttpClient client;
    readonly Telemetry tracking;
    static readonly HttpClient network=new HttpClient { Timeout=TimeSpan.FromMinutes(2), MaxResponseContentBufferSize=1024*1024 };
    public Updates(string repository,string directory,HttpClient http=null,Telemetry tracking=null) {
        if(!Regex.IsMatch(repository??"",@"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*\z"))throw new ArgumentException("Invalid update repository");
        repo=repository;folder=directory;client=http??network;this.tracking=tracking;
    }
    static bool Stable(string tag,out Version version){
        version=null;
        if(!Regex.IsMatch(tag??"",@"\Av?(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z"))return false;
        Version parsed;
        if(!Version.TryParse(tag.TrimStart('v'),out parsed) || parsed.Major>65534 || parsed.Minor>65534 || parsed.Build>65534)return false;
        version=new Version(parsed.Major,parsed.Minor,parsed.Build,0);return true;
    }
    static string Hash(string file){
        using(var stream=File.OpenRead(file))return Hash(stream);
    }
    static string Hash(Stream stream){
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
    }
    static bool ValidBinary(string file,Version expected,string digest){
        if(!File.Exists(file) || new FileInfo(file).Length>Limit || Hash(file)!=digest)return false;
        return MatchesVersion(file,expected);
    }
    static bool MatchesVersion(string file,Version version){
        return FileVersionInfo.GetVersionInfo(file).ProductName=="Lumine 2 Launcher" && AssemblyName.GetAssemblyName(file).Version==version;
    }
    static void Promote(string temp,string destination){
        if(File.Exists(destination))File.Replace(temp,destination,null);else File.Move(temp,destination);
    }
    static async Task CopyExact(Stream input,FileStream output,long size,CancellationToken token){
        var buffer=new byte[65536];int n;
        while((n=await input.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))>0){
            if(output.Length+n>size)throw new InvalidDataException("更新文件大小不符。");
            await output.WriteAsync(buffer,0,n,token).ConfigureAwait(false);
        }
        if(output.Length!=size)throw new InvalidDataException("更新文件不完整。");
    }
    async Task<AvailableUpdate> StageFromPackage(string file,long size,string digest,Version version,CancellationToken token){
        if(!File.Exists(file))return null;
        using(var stream=File.OpenRead(file)){
            if(stream.Length!=size || Hash(stream)!=digest)return null;
            stream.Position=0;
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read)){
                var entries=zip.Entries.Where(e=>e.FullName==LauncherEntry).Take(2).ToArray();
                if(entries.Length!=1 || entries[0].Length<=0 || entries[0].Length>Limit)
                    throw new InvalidDataException("更新压缩包中的启动器缺失、重复或大小异常。");
                string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".next");
                try{
                    using(var input=entries[0].Open())
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                        await CopyExact(input,output,entries[0].Length,token).ConfigureAwait(false);
                    if(!MatchesVersion(temp,version))throw new InvalidDataException("压缩包中的启动器版本不符。");
                    string candidate=Path.Combine(folder,"launcher.next");
                    string binaryDigest=Hash(temp);
                    Promote(temp,candidate);
                    return new AvailableUpdate{Version=version,Digest=binaryDigest,File=candidate};
                }finally{File.Delete(temp);}
            }
        }
    }
    async Task<HttpResponseMessage> Get(string url,bool stream,ApiCall call){
        using(var request=new HttpRequestMessage(HttpMethod.Get,url)){
            request.Headers.UserAgent.ParseAdd("Lumine2Launcher/"+Services.VersionText);
            return await call.Get(client,request,stream?HttpCompletionOption.ResponseHeadersRead:HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
        }
    }
    public async Task<AvailableUpdate> Prepare(CancellationToken token){
        ReleaseInfo release;
        using(var call=new ApiCall(tracking,Telemetry.ReleasePath,token))
        using(var answer=await Get("https://api.github.com/repos/"+repo+"/releases/latest",false,call).ConfigureAwait(false)){
            if(answer.StatusCode==HttpStatusCode.NotFound)return null;
            answer.EnsureSuccessStatusCode();
            release=Storage.Json.Deserialize<ReleaseInfo>(await answer.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        Version version;
        if(release==null || release.draft || release.prerelease || !Stable(release.tag_name,out version) || version<=Services.Current)return null;
        var asset=(release.assets??new ReleaseAsset[0]).SingleOrDefault(a=>a.name==Asset);
        if(asset==null || asset.size<=0 || asset.size>Limit || !Regex.IsMatch(asset.digest??"",@"\Asha256:[a-fA-F0-9]{64}\z"))
            throw new InvalidDataException("新版发布文件不完整，请稍后重试。");
        string digest=asset.digest.Substring(7).ToLowerInvariant();
        Directory.CreateDirectory(folder);
        string cached=Path.Combine(folder,"launcher.zip");
        var update=await StageFromPackage(cached,asset.size,digest,version,token).ConfigureAwait(false);
        if(update!=null)return update;
        string tmp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".download");
        try {
            string url="https://github.com/"+repo+"/releases/download/"+release.tag_name+"/"+Asset;
            using(var call=new ApiCall(tracking,Telemetry.UpdatePath,token))
            using(var reply=await Get(url,true,call).ConfigureAwait(false)){
                reply.EnsureSuccessStatusCode();
                using(token.Register(reply.Dispose))
                using(var input=await reply.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                    await CopyExact(input,output,asset.size,token).ConfigureAwait(false);
            }
            update=await StageFromPackage(tmp,asset.size,digest,version,token).ConfigureAwait(false);
            if(update==null)throw new InvalidDataException("更新压缩包的 SHA-256 校验失败。");
            Promote(tmp,cached);
            return update;
        }finally{File.Delete(tmp);}
    }
    public static void Handoff(AvailableUpdate update,bool restart){
        string self=Assembly.GetExecutingAssembly().Location;
        string helper=Path.Combine(Path.GetDirectoryName(update.File),"apply.exe");
        File.Copy(self,helper,true);
        using(var owner=Process.GetCurrentProcess()){
            string args="--apply-update "+owner.Id+" "+Child.Quote(Path.GetFileName(self))+" "+update.Version.ToString(3)+" "+update.Digest+" "+(restart?"1":"0");
            using(var process=Process.Start(new ProcessStartInfo(helper,args){UseShellExecute=false,CreateNoWindow=true})){}
        }
    }
    public static int Apply(string[] args){
        if(args.Length!=6)return 2;
        try {
            string self=Assembly.GetExecutingAssembly().Location;
            var dir=new FileInfo(self).Directory;
            if(!Path.GetFileName(self).Equals("apply.exe",StringComparison.OrdinalIgnoreCase) || dir.Name!="update" || dir.Parent==null || dir.Parent.Name!="LumineData" || dir.Parent.Parent==null)return 2;
            int pid;Version next;string name=args[2];
            if(!Int32.TryParse(args[1],out pid) || pid<=0 || name!=Path.GetFileName(name) || !name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
               !Stable(args[3],out next) || next<=Services.Current || !Regex.IsMatch(args[4],@"\A[a-f0-9]{64}\z") || (args[5]!="1" && args[5]!="0"))return 2;
            string target=Path.Combine(dir.Parent.Parent.FullName,name),stage=Path.Combine(dir.FullName,"launcher.next"),backup=Path.Combine(dir.FullName,"previous.exe");
            try {
                using(var owner=Process.GetProcessById(pid)){
                    if(!String.Equals(owner.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase) || !owner.WaitForExit(90000))return 3;
                }
            } catch(ArgumentException){} catch(InvalidOperationException){}
            using(var guard=new Mutex(false,@"Local\Lumine2PortableLauncher-v1")){
                bool owns;
                try{owns=guard.WaitOne(5000);}catch(AbandonedMutexException){owns=true;}
                if(!owns)return 3;
                try {
                    if(!ValidBinary(stage,next,args[4]) || !ValidBinary(target,Services.Current,Hash(self)))return 4;
                    for(int attempt=0;;attempt++){
                        try{File.Replace(stage,target,backup);break;}
                        catch(IOException){if(attempt>=15)throw;Thread.Sleep(250);}
                    }
                } finally{guard.ReleaseMutex();}
            }
            if(args[5]=="1"){
                try{using(var child=Process.Start(new ProcessStartInfo(target){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(target)})){}}
                catch{File.Replace(backup,target,null);throw;}
            }
            return 0;
        }catch(Exception ex){
            try{File.WriteAllText(Path.Combine(Storage.Base,"update-error.txt"),ex.GetType().Name);}catch{}
            return 1;
        }
    }
}
}
