using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Lumine {
internal sealed class WeightFile {
    public string name {get;set;} public long size {get;set;} public string sha256 {get;set;}
}
internal sealed class Release {
    public string repo {get;set;} public string revision {get;set;} public WeightFile[] files {get;set;}
    public static Release Official() { return Storage.Json.Deserialize<Release>(Storage.ReadResource("model.json")); }
}
internal sealed class Transfer {
    public readonly long Done,Total; public readonly string Message;
    public Transfer(long done,long total,string message){Done=done;Total=total;Message=message;}
}
internal sealed class ModelSpace {
    public long ToDownload,AdditionalBytes;
    public string Conflict;
}
internal sealed class ModelDownload {
    // Bounded ranges also work with download gateways that cap a single response.
    const long Chunk = 16L*1024*1024;
    static readonly HttpClient Http = new HttpClient {Timeout=TimeSpan.FromMinutes(5)};
    static string Partial(string path,Release release) {
        return path+"."+release.revision.Substring(0,8)+".partial";
    }
    public static ModelSpace Measure(string dir,Release release) {
        var plan=new ModelSpace();
        long balance=0;
        foreach(var item in release.files) {
            string path=Path.Combine(dir,item.name);
            var final=new FileInfo(path);
            if(final.Exists){
                if(final.Length!=item.size && plan.Conflict==null)plan.Conflict=item.name;
                continue;
            }
            var part=new FileInfo(Partial(path,release));
            long length=part.Exists?part.Length:0;
            plan.ToDownload+=item.size-(length<=item.size?length:0);
            // Oversized partials are truncated when their turn comes, not all at startup.
            balance+=item.size-length;
            plan.AdditionalBytes=Math.Max(plan.AdditionalBytes,balance);
        }
        return plan;
    }
    public static Task Download(string dir,IProgress<Transfer> progress,CancellationToken token,Telemetry tracking=null) {
        var release=Release.Official();
        return Run(dir,release,new Uri("https://huggingface.co/"+release.repo+"/resolve/"+release.revision+"/"),progress,token,tracking:tracking);
    }
    public static async Task Run(string dir,Release release,Uri root,IProgress<Transfer> progress,CancellationToken token,int readIdleMs=60000,Telemetry tracking=null) {
        Directory.CreateDirectory(dir);
        // Distinct portable launcher copies may point at the same checkpoint.
        using (var guard=new FileStream(Path.Combine(dir,".lumine-download.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)) {
            await Task.Run(delegate{
                var space=Measure(dir,release);
                if(space.Conflict!=null)throw new InvalidDataException(space.Conflict+" 已存在，但文件大小与官方权重不同。请核对模型目录。");
                long? available=MachineDiagnostics.FreeSpace(dir);
                if(available.HasValue && space.AdditionalBytes>available.Value)
                    throw new IOException(MachineDiagnostics.DiskShortfall(space.AdditionalBytes-available.Value));
            },token).ConfigureAwait(false);
            long total=release.files.Sum(f=>f.size),finished=0;
            foreach(var item in release.files) {
                token.ThrowIfCancellationRequested();
                string path=Path.Combine(dir,item.name);
                if(File.Exists(path)) {
                    progress.Report(new Transfer(finished,total,"校验 "+item.name));
                    if(new FileInfo(path).Length!=item.size || !await Valid(path,item.sha256,token).ConfigureAwait(false))
                        throw new InvalidDataException(item.name+" 已存在，但与官方校验值不同。请选择新的模型目录，或移走该文件后重试。");
                } else {
                    string part=Partial(path,release);
                    using(var output=new FileStream(part,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,262144,true)) {
                        if(output.Length>item.size) output.SetLength(0);
                        output.Position=output.Length;
                        int failures=0;
                        while(output.Position<item.size) {
                            token.ThrowIfCancellationRequested();
                            long offset=output.Position;
                            long end=Math.Min(item.size-1,offset+Chunk-1);
                            try {
                                // Distinct URLs prevent a CDN or proxy from reusing an expired signed range.
                                var uri=new Uri(root,Uri.EscapeDataString(item.name)+"?download=true&offset="+offset+"&t="+DateTime.UtcNow.Ticks);
                                using(var request=new HttpRequestMessage(HttpMethod.Get,uri)) {
                                    request.Headers.Range=new RangeHeaderValue(offset,end);
                                    using(var call=new ApiCall(tracking,Telemetry.ModelPath,token))
                                    using(var reply=await call.Get(Http,request,HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                                    using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
                                    using(idle.Token.Register(reply.Dispose)) {
                                        reply.EnsureSuccessStatusCode();
                                        long limit=item.size;
                                        if(reply.StatusCode==HttpStatusCode.PartialContent) {
                                            var range=reply.Content.Headers.ContentRange;
                                            if(range==null || range.From!=offset || !range.To.HasValue || range.To.Value>end ||
                                                range.Length!=item.size) throw new IOException("下载服务返回了不匹配的文件范围。");
                                            limit=range.To.Value+1;
                                        } else if(reply.StatusCode==HttpStatusCode.OK) {
                                            if(offset!=0) {output.SetLength(0);output.Position=0;}
                                        } else throw new IOException("下载响应不完整。");
                                        idle.CancelAfter(readIdleMs);
                                        using(var stream=await reply.Content.ReadAsStreamAsync().ConfigureAwait(false)) {
                                            long before=output.Position;
                                            var buffer=new byte[262144];
                                            var clock=System.Diagnostics.Stopwatch.StartNew();
                                            long last=-1000;
                                            while(output.Position<limit) {
                                                token.ThrowIfCancellationRequested();
                                                int count=await stream.ReadAsync(buffer,0,(int)Math.Min(buffer.Length,limit-output.Position),idle.Token).ConfigureAwait(false);
                                                if(count==0) throw new EndOfStreamException("连接提前结束。");
                                                idle.CancelAfter(readIdleMs);
                                                await output.WriteAsync(buffer,0,count,token).ConfigureAwait(false);
                                                if(clock.ElapsedMilliseconds-last>=180 || output.Position==limit) {
                                                    progress.Report(new Transfer(finished+output.Position,total,item.name));last=clock.ElapsedMilliseconds;
                                                }
                                            }
                                            if(output.Position<=before) throw new IOException("下载没有进展。");
                                        }
                                    }
                                }
                                failures=0;
                            } catch(Exception ex) {
                                token.ThrowIfCancellationRequested();
                                if(!(ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is ObjectDisposedException)) throw;
                                if(++failures>4) throw new IOException("模型下载失败，请检查网络后重试。",ex);
                                progress.Report(new Transfer(finished+output.Position,total,"正在重连 · "+item.name));
                            }
                            if(failures>0) await Task.Delay(failures*700,token).ConfigureAwait(false);
                        }
                    }
                    progress.Report(new Transfer(finished+item.size,total,"校验 "+item.name));
                    if(!await Valid(part,item.sha256,token).ConfigureAwait(false)) {
                        File.Delete(part);
                        throw new InvalidDataException(item.name+" 下载校验失败，可重新下载。");
                    }
                    File.Move(part,path);
                }
                finished+=item.size;
            }
            progress.Report(new Transfer(total,total,"模型已校验，可以加载"));
        }
    }
    static Task<bool> Valid(string path,string expected,CancellationToken token) {
        return Task.Run(delegate {
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,1048576,FileOptions.SequentialScan))
            using(var hash=SHA256.Create()) {
                var b=new byte[1048576]; int n;
                while((n=f.Read(b,0,b.Length))>0) {token.ThrowIfCancellationRequested();hash.TransformBlock(b,0,n,b,0);}
                hash.TransformFinalBlock(new byte[0],0,0);
                return BitConverter.ToString(hash.Hash).Replace("-","").Equals(expected,StringComparison.OrdinalIgnoreCase);
            }
        },token);
    }
}
}

