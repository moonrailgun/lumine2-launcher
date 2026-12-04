using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Lumine {
internal enum Usage { ModelVerified, ModelLoaded, GameStarted, GameStopped }

internal sealed class Telemetry {
    internal const string ReleasePath="/repos/[owner]/[repo]/releases/latest";
    internal const string UpdatePath="/[owner]/[repo]/releases/download/[tag]/Lumine2Launcher-Windows-x64.zip";
    internal const string ModelPath="/[owner]/[repo]/resolve/[revision]/[file]";
    readonly HttpClient http;
    readonly Uri address;
    readonly string application;
    readonly object gate=new object();
    readonly Queue<object> queue=new Queue<object>();
    readonly ConditionalWeakTable<Exception,object> errors=new ConditionalWeakTable<Exception,object>();
    readonly Timer timer;
    CancellationTokenSource enabled;
    Task sender=Task.FromResult(0);
    bool sending,started;
    string screen;
    static readonly HttpClient network=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false,UseCookies=false }) { Timeout=TimeSpan.FromSeconds(5) };

    public Telemetry(Services config,bool allow,HttpClient client=null){
        http=client??network;application=config.applicationId;
        Uri root;
        if(!String.IsNullOrWhiteSpace(application) && Uri.TryCreate(config.serverUrl,UriKind.Absolute,out root) &&
           (root.Scheme=="https" || (root.IsLoopback && root.Scheme=="http")) && root.UserInfo=="" && root.Query=="" && root.Fragment=="")
            address=new Uri(root.AbsoluteUri.TrimEnd('/')+"/api/application/batch");
        timer=new Timer(_=>Flush(),null,Timeout.Infinite,Timeout.Infinite);
        SetEnabled(allow);
    }
    public bool Configured {get{return address!=null;}}
    public void SetEnabled(bool allow){
        CancellationTokenSource previous=null;
        lock(gate){
            if(allow && Configured && enabled==null)enabled=new CancellationTokenSource();
            if(!allow && enabled!=null){
                previous=enabled;enabled=null;started=false;screen=null;
                queue.Clear();timer.Change(Timeout.Infinite,Timeout.Infinite);
            }
        }
        if(previous!=null)Task.Run(delegate{try{previous.Cancel();}finally{previous.Dispose();}});
    }
    public void Start(){
        lock(gate){
            if(enabled==null || started)return;
            started=true;
            Add("identify",new Dictionary<string,object>{{"data",new{version=Services.VersionText,os="Windows"}}});
        }
    }
    public void Screen(string page){
        if(page!="Console" && page!="Library" && page!="History" && page!="Settings" && page!="Credits" && page!="Preview")return;
        string route="/"+page.ToLowerInvariant();
        lock(gate){
            if(!started || screen==route)return;
            screen=route;
            Add("event",new Dictionary<string,object>{{"screen",route}});
        }
    }
    public void Event(Usage kind){
        Named(kind.ToString(),new{version=Services.VersionText});
    }
    public void Api(string method,string path,int status,long duration){
        if(method!="GET" && method!="POST")return;
        if(path!="/health" && path!="/reset" && path!="/v1/chat/completions" && path!=ReleasePath && path!=UpdatePath && path!=ModelPath)return;
        if(status<0 || status>599 || duration<0)return;
        Named("API Request",new{method,path,status,duration});
    }
    public void Error(Exception error,bool fatal){
        if(error==null)return;
        lock(gate){
            object marker;
            if(!started || errors.TryGetValue(error,out marker))return;
            errors.Add(error,new object());
            var type=error.GetType().Name;
            Named("App Error",new{name=type.Substring(0,Math.Min(type.Length,500)),isFatal=fatal});
        }
        Flush();
    }
    public void WorkerError(){
        Named("App Error",new{name="InferenceWorkerError",isFatal=false});
        Flush();
    }
    void Named(string name,object data){
        lock(gate){if(started)Add("event",new Dictionary<string,object>{{"name",name},{"data",data}});}
    }
    // Called under gate. Keep the UI independent of network speed, including when offline.
    void Add(string type,Dictionary<string,object> payload){
        if(queue.Count>=1024)return;
        payload.Add("application",application);payload.Add("os","Windows");
        queue.Enqueue(new{type,payload});
        if(!sending && queue.Count==1)timer.Change(200,Timeout.Infinite);
        if(queue.Count==100)Flush();
    }
    public Task Flush(){
        lock(gate){
            if(!sending && queue.Count>0){
                sending=true;sender=Task.Run((Func<Task>)Drain);
            }
            return sender;
        }
    }
    public void FlushOnExit(){
        var drain=Flush();
        if(!drain.IsCompleted){
            // The window and its mutex can close immediately. Give the last batch
            // a bounded opportunity to finish after the dispatcher has returned.
            new Thread(()=>{try{drain.Wait(1500);}catch(AggregateException){}}){Name="Tianji exit flush"}.Start();
        }
    }
    async Task Drain(){
        while(true){
            object[] events;CancellationToken token;
            lock(gate){
                if(enabled==null || queue.Count==0){sending=false;return;}
                events=new object[Math.Min(100,queue.Count)];
                for(int i=0;i<events.Length;i++)events[i]=queue.Dequeue();
                token=enabled.Token;
            }
            try{
                using(var message=new HttpRequestMessage(HttpMethod.Post,address)){
                    message.Headers.UserAgent.ParseAdd("Lumine2Launcher/"+Services.VersionText);
                    var json=new JavaScriptSerializer().Serialize(new{events});
                    message.Content=new StringContent(json,Encoding.UTF8,"application/json");
                    using(var response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false)){}
                }
            }catch(Exception){/* Telemetry is best effort. Never fail the user's operation. */}
        }
    }
}

// Measures one application request, including streaming reads where applicable.
internal sealed class ApiCall : IDisposable {
    readonly Telemetry tracking;
    readonly string path;
    readonly CancellationToken cancellation;
    readonly Stopwatch elapsed=Stopwatch.StartNew();
    int status;
    bool cancelled;
    public ApiCall(Telemetry tracking,string path,CancellationToken cancellation){
        this.tracking=tracking;this.path=path;this.cancellation=cancellation;
    }
    public async Task<HttpResponseMessage> Get(HttpClient client,HttpRequestMessage request,HttpCompletionOption mode){
        try{
            var response=await client.SendAsync(request,mode,cancellation).ConfigureAwait(false);
            status=(int)response.StatusCode;
            return response;
        }catch(OperationCanceledException){cancelled=true;throw;}
    }
    public void Dispose(){
        if(tracking!=null && !cancelled && !cancellation.IsCancellationRequested)
            tracking.Api("GET",path,status,elapsed.ElapsedMilliseconds);
    }
}
}
