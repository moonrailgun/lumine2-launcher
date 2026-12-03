using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Lumine {
internal sealed class GpuDevice {
    // NVML enumerates physical GPUs. Report each adapter by name; their memory is not pooled.
    const string Nvml="nvml.dll";
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total,Free,Used; }
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlInit_v2();
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlShutdown();
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr device);
    [DllImport(Nvml,ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetName(IntPtr device,StringBuilder name,uint length);
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device,out Memory memory);
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlDeviceGetCudaComputeCapability(IntPtr device,out int major,out int minor);
    [DllImport(Nvml,ExactSpelling=true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlSystemGetDriverVersion(StringBuilder version,uint length);
    [DllImport(Nvml)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] static extern int nvmlSystemGetCudaDriverVersion_v2(out int version);

    public string Details,MemoryText,Issue;
    public static GpuDevice Read() {
        var result=new GpuDevice {Details="无法读取 NVIDIA 驱动信息。",MemoryText="显存读数不可用",Issue="请检查 NVIDIA 驱动并重新检测。"};
        try {
            if(nvmlInit_v2()!=0)return result;
            try {
                uint count;
                if(nvmlDeviceGetCount_v2(out count)!=0 || count==0)return result;
                var details=new List<string>();
                var readings=new List<string>();
                var driver=new StringBuilder(96);
                nvmlSystemGetDriverVersion(driver,(uint)driver.Capacity);
                int cuda;
                if(nvmlSystemGetCudaDriverVersion_v2(out cuda)!=0)cuda=0;
                bool supported=false,unknown=false;
                for(uint i=0;i<count;i++) {
                    IntPtr device;
                    if(nvmlDeviceGetHandleByIndex_v2(i,out device)!=0){unknown=true;continue;}
                    var name=new StringBuilder(128);
                    string label=nvmlDeviceGetName(device,name,(uint)name.Capacity)==0?name.ToString():"GPU "+i;
                    int major,minor;
                    bool capability=nvmlDeviceGetCudaComputeCapability(device,out major,out minor)==0;
                    supported|=capability && (major>8 || (major==8 && minor>=9));
                    unknown|=!capability;
                    Memory memory;
                    bool read=nvmlDeviceGetMemoryInfo(device,out memory)==0 && memory.Total>0 && memory.Free<=memory.Total;
                    string vram=read?String.Format("{0} / {1} GiB",MachineDiagnostics.GiB((long)memory.Free),MachineDiagnostics.GiB((long)memory.Total)):"读数不可用";
                    readings.Add(label+" · 可用显存 "+vram);
                    details.Add(label+" · 计算能力 "+(capability?major+"."+minor:"未知")+" · 可用显存 "+vram);
                }
                if(details.Count==0)return result;
                details.Add("NVIDIA 驱动 "+(driver.Length==0?"未知":driver.ToString())+" · CUDA 驱动支持 "+(cuda==0?"未知":(cuda/1000)+"."+((cuda%1000)/10)));
                result.Details=String.Join("\n",details);
                result.MemoryText=String.Join("\n",readings);
                result.Issue=!supported?(unknown?"未能确认 GPU 计算能力，请检查驱动。":"本地推理需要计算能力 8.9 或更高的 NVIDIA GPU。"):
                    cuda==0?"未能确认 CUDA 驱动版本。":cuda<13000?"请更新至兼容 CUDA 13 的 NVIDIA 驱动。":"";
                return result;
            } finally { nvmlShutdown(); }
        }catch(DllNotFoundException){return result;}
        catch(EntryPointNotFoundException){return result;}
        catch(BadImageFormatException){return result;}
    }
}

internal sealed class MachineDiagnostics {
    [StructLayout(LayoutKind.Sequential)] class MemoryStatus {
        public uint Length,Load;
        public ulong Total,Available,TotalPage,AvailablePage,TotalVirtual,AvailableVirtual,Extended;
    }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx([In,Out] MemoryStatus status);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct WindowsVersion {
        public uint Size,Major,Minor,Build,Platform;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string ServicePack;
    }
    [DllImport("ntdll")] static extern int RtlGetVersion(ref WindowsVersion version);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern bool GetDiskFreeSpaceEx(string path,out long available,out long total,out long free);
    public string Summary,Details;
    public bool NeedsAttention;
    public static string GiB(long bytes){return (bytes/1073741824.0).ToString("0.0",CultureInfo.CurrentCulture);}
    public static long? FreeSpace(string folder) {
        for(var dir=new DirectoryInfo(folder);dir!=null;dir=dir.Parent) {
            if(!dir.Exists)continue;
            long available,total,free;
            return GetDiskFreeSpaceEx(dir.FullName,out available,out total,out free)?(long?)available:null;
        }
        return null;
    }
    public static string DiskShortfall(long bytes) {
        return "模型目录所在盘空间不足，还差 "+Math.Max(1,(long)Math.Ceiling(bytes/1048576.0))+" MiB。请释放空间或更换模型目录。";
    }
    public static MachineDiagnostics Read(string model,string runtime) {
        var lines=new List<string>();
        var issues=new List<string>();
        var version=new WindowsVersion {Size=(uint)Marshal.SizeOf(typeof(WindowsVersion))};
        if(RtlGetVersion(ref version)==0) {
            lines.Add("Windows x64 · Build "+version.Build);
            if(version.Build<19041)issues.Add("请升级至 Windows 10 2004 或更高版本。");
        }
        var gpu=GpuDevice.Read();
        lines.Add(gpu.Details);
        if(gpu.Issue!="")issues.Add(gpu.Issue);
        var release=Release.Official();
        var ram=new MemoryStatus {Length=(uint)Marshal.SizeOf(typeof(MemoryStatus))};
        if(GlobalMemoryStatusEx(ram)){
            lines.Add("系统内存 · 可用 "+GiB((long)ram.Available)+" / "+GiB((long)ram.Total)+" GiB");
            if((long)ram.Total<release.files.Where(f=>f.name.EndsWith(".safetensors")).Sum(f=>f.size))
                issues.Add("物理内存小于原始权重体积，加载时可能需要系统分页。");
        }
        var plan=ModelDownload.Measure(model,release);
        long? free=FreeSpace(model),runtimeFree=FreeSpace(runtime);
        lines.Add("模型目录 "+model+" · 可用 "+Space(free)+" · 待下载 "+GiB(plan.ToDownload)+" GiB");
        if(plan.Conflict!=null)issues.Add("模型目录中的 "+plan.Conflict+" 与官方文件大小不同，请核对所选目录。");
        bool installed=Storage.RuntimeReady(runtime);
        lines.Add("运行环境 "+runtime+" · 可用 "+Space(runtimeFree)+(installed?" · 已安装":" · 待安装"));
        // The verified Windows environment uses over 4 GiB before temporary installation files.
        if(!installed && runtimeFree.HasValue && runtimeFree.Value<4L*1073741824)
            issues.Add("运行环境盘不足 4 GiB，建议更换目录或释放空间后再安装。");
        if(!free.HasValue || !runtimeFree.HasValue)issues.Add("无法读取目录所在盘，请检查所选路径。");
        if(free.HasValue && plan.AdditionalBytes>free.Value)issues.Add(DiskShortfall(plan.AdditionalBytes-free.Value));
        lines.AddRange(issues);
        return new MachineDiagnostics {NeedsAttention=issues.Count>0,Summary=issues.Count>0?issues[0]:"系统、GPU 驱动和模型下载空间检查通过",Details=String.Join("\n",lines)};
    }
    static string Space(long? bytes){return bytes.HasValue?GiB(bytes.Value)+" GiB":"未知";}
    public static string EngineWarning(Dictionary<string,object> health) {
        object raw;
        if(health==null || !health.TryGetValue("offload",out raw))return "";
        var offload=raw as Dictionary<string,object>;
        if(offload==null)return "";
        if(offload.TryGetValue("streaming",out raw) && Equals(raw,true))return "引擎正在流式卸载权重。可降低游戏纹理质量，或缩短模型上下文。";
        if(offload.TryGetValue("wddm_spill_risk",out raw) && Equals(raw,true))return "引擎报告显存换页风险。可降低纹理质量或关闭占显存的应用。";
        return "";
    }
}

internal sealed class RecentLatency {
    const int Limit=20;
    readonly Queue<int> samples=new Queue<int>();
    public void Clear(){samples.Clear();}
    public void Add(int ms) {
        if(ms<0)return;
        if(samples.Count==Limit)samples.Dequeue();
        samples.Enqueue(ms);
    }
    public string Text {
        get {
            if(samples.Count==0)return "";
            var sorted=samples.OrderBy(v=>v).ToArray();
            int index=(int)Math.Ceiling(sorted.Length*0.95)-1;
            return String.Format("最近 {0} 步 · 平均 {1:0} ms · P95 {2} ms",sorted.Length,samples.Average(),sorted[index]);
        }
    }
}
}
