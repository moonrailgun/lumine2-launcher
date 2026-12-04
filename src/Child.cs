using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Lumine {
// The small host joins its own kill-on-close job before launching Python. This
// also contains the extra interpreter process created by a Windows virtualenv.
internal sealed class Child : IDisposable {
    Process p;
    public Task<int> Completion {get;private set;}
    public Child(string exe,string args,string cwd,Action<string> output,Action<string> error,
                 System.Collections.Generic.IDictionary<string,string> env=null) {
        var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--child") {
            WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        info.EnvironmentVariables["L2_EXEC"]=exe;
        info.EnvironmentVariables["L2_ARGS"]=args;
        info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        info.EnvironmentVariables["PYTHONUTF8"]="1";
        info.EnvironmentVariables["PYTHONUNBUFFERED"]="1";
        if(env!=null) foreach(var kv in env) info.EnvironmentVariables[kv.Key]=kv.Value;
        p=new Process {StartInfo=info};
        p.Start();
        // The WinExe host waits for a handshake, so the parent can contain it
        // before it creates any descendants, even on very fast process starts.
        try {
            job=NewJob();
            if(!AssignProcessToJobObject(job,p.Handle)) throw new Win32Exception();
            p.StandardInput.BaseStream.WriteByte(10);p.StandardInput.BaseStream.Flush();
        } catch { try { p.Kill(); } catch {} Dispose();throw; }
        Process running=p;
        var stdout=Pump(running.StandardOutput,output);
        var stderr=Pump(running.StandardError,error);
        Completion=Task.Run(async delegate {
            running.WaitForExit();
            await Task.WhenAll(stdout,stderr).ConfigureAwait(false);
            return running.ExitCode;
        });
    }
    static async Task Pump(StreamReader reader,Action<string> receive) {
        string line;
        while((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null) if(receive!=null) receive(line);
    }
    public bool Send(object cmd) {
        if(p==null || p.HasExited) return false;
        byte[] bytes=Encoding.UTF8.GetBytes(Storage.Json.Serialize(cmd)+"\n");
        try { p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);p.StandardInput.BaseStream.Flush();return true; }
        catch(IOException){return false;}
    }
    public void Kill() {
        if(job!=IntPtr.Zero) { CloseHandle(job);job=IntPtr.Zero; }
    }
    public void Dispose() {
        Kill();
        if(p!=null && (Completion==null || Completion.IsCompleted)) { p.Dispose();p=null; }
    }
    public static string Quote(string s) {
        if(s==null) s="";
        var b=new StringBuilder("\""); int count=0;
        foreach(char c in s) {
            if(c=='\\'){count++;continue;}
            if(c=='"') {b.Append('\\',count*2+1).Append(c);}
            else {b.Append('\\',count).Append(c);}
            count=0;
        }
        return b.Append('\\',count*2).Append('"').ToString();
    }
    IntPtr job;
    [StructLayout(LayoutKind.Sequential)] struct Basic { public long a,b;public uint flags;public UIntPtr min,max;public uint count;public UIntPtr affinity;public uint priority,scheduling; }
    [StructLayout(LayoutKind.Sequential)] struct Limits {public Basic basic; public ulong a,b,c,d,e,f;public UIntPtr g,h,i,j;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Startup {
        public int cb;public string reserved,desktop,title;public int x,y,xs,ys,xc,yc,fill,flags;public short show,len;public IntPtr data,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr process,thread; public uint pid,tid; }
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr CreateJobObject(IntPtr attr,string name);
    [DllImport("kernel32",SetLastError=true)] static extern bool SetInformationJobObject(IntPtr j,int type,ref Limits info,int size);
    [DllImport("kernel32",SetLastError=true)] static extern bool AssignProcessToJobObject(IntPtr j,IntPtr p);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32")] static extern bool SetHandleInformation(IntPtr h,int mask,int flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(string app,StringBuilder command,IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr env,string dir,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr h,out int code);
    static IntPtr NewJob() {
        var j=CreateJobObject(IntPtr.Zero,null);var l=new Limits();l.basic.flags=0x2000;
        if(j==IntPtr.Zero) throw new Win32Exception();
        if(!SetInformationJobObject(j,9,ref l,Marshal.SizeOf(l))) {int n=Marshal.GetLastWin32Error();CloseHandle(j);throw new Win32Exception(n);}
        return j;
    }
    public static int Host() {
        var input=GetStdHandle(-10);var handshake=new byte[1];
        // .NET Framework can prepend the console encoding's BOM to redirected stdin.
        // Stop at the handshake LF without buffering any of the first JSON message.
        uint read;
        for(int skipped=0;;skipped++){
            if(!ReadFile(input,handshake,1,out read,IntPtr.Zero) || read!=1)return 2;
            if(handshake[0]==(byte)'\n')break;
            if(skipped==4)return 2; // Encoding preambles are at most four bytes.
        }
        string exe=Environment.GetEnvironmentVariable("L2_EXEC"),args=Environment.GetEnvironmentVariable("L2_ARGS");
        Environment.SetEnvironmentVariable("L2_EXEC",null);Environment.SetEnvironmentVariable("L2_ARGS",null);
        var si=new Startup {cb=Marshal.SizeOf(typeof(Startup)),flags=0x100,input=input,output=GetStdHandle(-11),error=GetStdHandle(-12)};
        foreach(var h in new[]{si.input,si.output,si.error}) SetHandleInformation(h,1,1);
        ProcessInfo pi;
        if(!CreateProcess(exe,new StringBuilder(Quote(exe)+" "+args),IntPtr.Zero,IntPtr.Zero,true,0x08000000,IntPtr.Zero,null,ref si,out pi)){
            Console.Error.WriteLine(new Win32Exception().Message);return 3;
        }
        CloseHandle(pi.thread);
        WaitForSingleObject(pi.process,0xffffffff);int exit;GetExitCodeProcess(pi.process,out exit);CloseHandle(pi.process);return exit;
    }
    [DllImport("kernel32",SetLastError=true)] static extern bool ReadFile(IntPtr h,byte[] b,uint n,out uint got,IntPtr over);
}
}

