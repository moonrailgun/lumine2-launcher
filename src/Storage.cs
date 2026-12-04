using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace Lumine {
internal static class Storage {
    public static readonly string Base = AppDomain.CurrentDomain.BaseDirectory;
    public static readonly string Data = Path.Combine(Base, "LumineData");
    public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4194304 };
    public static Stream Resource(string name) {
        var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (s == null) throw new FileNotFoundException(name);
        return s;
    }
    public static string ReadResource(string name) {
        using (var reader = new StreamReader(Resource(name), Encoding.UTF8)) return reader.ReadToEnd();
    }
    public static string Tool(string name) {
        string content = ReadResource(name);
        string dir = Path.Combine(Data, "app");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir,name);
        if (!File.Exists(path) || File.ReadAllText(path) != content)
            AtomicWrite(path, content, new UTF8Encoding(name.EndsWith(".ps1", StringComparison.Ordinal)));
        return path;
    }
    public static void AtomicWrite(string path, string content, Encoding encoding) {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,content,encoding);
            if (File.Exists(path)) File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static string ServerPython(string root) {
        string dir = Path.Combine(root,"server");
        string native = Path.Combine(dir,".venv-windows","Scripts","python.exe");
        return File.Exists(native) ? native : Path.Combine(dir,".venv","Scripts","python.exe");
    }
    public static string ClientPython(string root) {
        return File.Exists(Path.Combine(root,"server",".venv-windows",".lumine-client-ready"))
            ? ServerPython(root) : Path.Combine(root,"client",".venv","Scripts","python.exe");
    }
    public static bool RuntimeReady(string root) {
        return File.Exists(Path.Combine(root,"server","sash","server.py")) &&
            File.Exists(Path.Combine(root,"server","start.ps1")) && File.Exists(ServerPython(root)) && File.Exists(ClientPython(root));
    }
    public static void RebindManagedPython(string root) {
        string marker=Path.Combine(root,".lumine-managed-python");
        if(!File.Exists(marker))return;
        string folder=File.ReadAllText(marker).Trim();
        if(folder!=Path.GetFileName(folder) || !folder.StartsWith("cpython-3.13",StringComparison.Ordinal))return;
        string home=Path.Combine(Data,"tools","python",folder);
        if(!File.Exists(Path.Combine(home,"python.exe")))return;
        string config=Path.Combine(root,"server",".venv-windows","pyvenv.cfg");
        string[] lines=File.ReadAllLines(config);
        for(int i=0;i<lines.Length;i++){
            if(!lines[i].StartsWith("home = ",StringComparison.OrdinalIgnoreCase))continue;
            string updated="home = "+home;
            if(!String.Equals(lines[i],updated,StringComparison.OrdinalIgnoreCase)){
                lines[i]=updated;AtomicWrite(config,String.Join("\n",lines)+"\n",new UTF8Encoding(false));
            }
            return;
        }
    }
    public static bool ModelReady(string folder) {
        try {
            if (!File.Exists(Path.Combine(folder,"config.json")) || !File.Exists(Path.Combine(folder,"tokenizer.json"))) return false;
            var index = Json.Deserialize<ModelIndex>(File.ReadAllText(Path.Combine(folder,"model.safetensors.index.json")));
            if(index.weight_map==null || index.weight_map.Count==0)return false;
            long payload=0;
            foreach(var f in index.weight_map.Values.Distinct()){
                if(Path.GetFileName(f)!=f || !f.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))return false;
                using(var stream=File.OpenRead(Path.Combine(folder,f)))using(var reader=new BinaryReader(stream)){
                    long header=reader.ReadInt64();
                    if(header<2 || header>100000000 || stream.Length<=8+header || reader.ReadByte()!='{')return false;
                    payload=checked(payload+stream.Length-8-header);
                }
            }
            return index.metadata==null || index.metadata.total_size==0 || payload==index.metadata.total_size;
        } catch { return false; }
    }
    private class ModelIndex { public Dictionary<string,string> weight_map {get;set;} public ModelMetadata metadata {get;set;} }
    private class ModelMetadata {public long total_size {get;set;}}
}
internal class Settings {
    public bool showGameFps {get;set;}
    public bool showFrameTime {get;set;}
    public bool showInferenceMs {get;set;}
    public bool autoRecord {get;set;}
    public int recordingSettingsVersion {get;set;}
    public int recordingMbps {get;set;}
    public int recordingFps {get;set;}
    // Zero selects constant QP. Positive values are fixed bitrate targets.
    public Settings(){showGameFps=true;showFrameTime=true;showInferenceMs=true;recordingFps=30;}
    public bool? usageStatistics {get;set;}
    public string runtime {get;set;}
    public string model {get;set;}
    public string preset {get;set;}
    public string goal {get;set;}
    public string template {get;set;}
    static string ConfigFile { get { return Path.Combine(Storage.Data,"settings.json"); } }
    static string Find(string fallback, string[] components, Func<string,bool> matches) {
        if (matches(fallback)) return fallback;
        DirectoryInfo ancestor = new DirectoryInfo(Storage.Base);
        for(int i=0; i<4 && ancestor!=null; i++,ancestor=ancestor.Parent) {
            var trial=components.Aggregate(ancestor.FullName,Path.Combine);
            if(matches(trial)) return trial;
        }
        return fallback;
    }
    static string Resolve(string path) {
        if (String.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Storage.Base,path)); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (PathTooLongException) { return null; }
    }
    static string Portable(string path) {
        if (String.IsNullOrWhiteSpace(path)) return null;
        var full=Path.GetFullPath(path);
        return full.StartsWith(Storage.Base,StringComparison.OrdinalIgnoreCase) ? full.Substring(Storage.Base.Length) : full;
    }
    public static Settings Load() {
        Settings s=null;
        if(File.Exists(ConfigFile)) {
            try { s=Storage.Json.Deserialize<Settings>(File.ReadAllText(ConfigFile)); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }
        s=s??new Settings();
        if(s.recordingSettingsVersion==0 && s.recordingMbps==16 && s.recordingFps==60){
            s.recordingMbps=0;s.recordingFps=30;
        }
        if(!new[]{0,8,16,24,40}.Contains(s.recordingMbps))s.recordingMbps=0;
        if(s.recordingFps!=30 && s.recordingFps!=60)s.recordingFps=30;
        s.runtime=Resolve(s.runtime)??Find(Path.Combine(Storage.Data,"engine"),new[]{"Lumine2"},Storage.RuntimeReady);
        s.model=Resolve(s.model)??Find(Path.Combine(Storage.Data,"models","Lumine2"),new[]{"models","Lumine2"},Storage.ModelReady);
        s.template=Resolve(s.template);
        s.goal=s.goal??"观察当前画面，推进主线任务。";
        s.preset=s.preset??"genshin_impact_cn";
        return s;
    }
    public void Save() {
        var obj=new Settings {runtime=Portable(runtime),model=Portable(model),template=Portable(template),preset=preset,goal=goal,usageStatistics=usageStatistics,
            showGameFps=showGameFps,showFrameTime=showFrameTime,showInferenceMs=showInferenceMs,
            autoRecord=autoRecord,recordingSettingsVersion=1,recordingMbps=recordingMbps,recordingFps=recordingFps};
        Storage.AtomicWrite(ConfigFile,Storage.Json.Serialize(obj),new UTF8Encoding(false));
    }
}
}

