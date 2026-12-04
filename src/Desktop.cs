using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Lumine {
internal class Target {
    public IntPtr Handle; public int Pid; public string Title,Process;
    public override string ToString(){return Title+"  ·  "+Process;}
}
internal static class Desktop {
    internal delegate bool EnumProc(IntPtr h,IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc cb,IntPtr param);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int count);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    internal static bool BelongsTo(IntPtr window,int expectedPid){
        int pid;return window!=IntPtr.Zero && GetWindowThreadProcessId(window,out pid)!=0 && pid==expectedPid;
    }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int left,top,right,bottom; }
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h,int key,out Rect bounds,int size);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h,out Rect bounds);
    internal static System.Drawing.Rectangle Bounds(IntPtr window){
        Rect r;
        if(DwmGetWindowAttribute(window,9,out r,16)!=0 && !GetWindowRect(window,out r))return System.Drawing.Rectangle.Empty;
        return System.Drawing.Rectangle.FromLTRB(r.left,r.top,r.right,r.bottom);
    }
    [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern bool AttachThreadInput(int from,int to,bool attach);
    [DllImport("kernel32")] static extern int GetCurrentThreadId();
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h,int cmd);
    [DllImport("user32")] internal static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32")] internal static extern int SetWindowLong(IntPtr h,int index,int value);
    [DllImport("user32")] internal static extern bool SetWindowDisplayAffinity(IntPtr h,uint value);
    [DllImport("user32")] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mods,uint key);
    [DllImport("user32")] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h,int key,out int v,int size);
    [DllImport("dwmapi")] internal static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int v,int size);
    [DllImport("user32")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("user32")] internal static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32")] internal static extern uint GetDpiForWindow(IntPtr h);
    public static List<Target> Windows() {
        var items=new List<Target>();int own=Process.GetCurrentProcess().Id;
        EnumWindows(delegate(IntPtr h,IntPtr unused){
            int pid;GetWindowThreadProcessId(h,out pid);
            if(pid==own || !IsWindowVisible(h) || (GetWindowLong(h,-20)&0x80)!=0)return true;
            int cloaked;if(DwmGetWindowAttribute(h,14,out cloaked,4)==0 && cloaked!=0)return true;
            var name=new StringBuilder(1024);
            if(GetWindowText(h,name,name.Capacity)==0)return true;
            try {
                using(var proc=Process.GetProcessById(pid)) {
                    if(proc.ProcessName=="ShellExperienceHost" || proc.ProcessName=="TextInputHost" || name.ToString()=="Program Manager") return true;
                    items.Add(new Target{Handle=h,Pid=pid,Title=name.ToString(),Process=proc.ProcessName+".exe"});
                }
            } catch(ArgumentException){} catch(InvalidOperationException){} catch(System.ComponentModel.Win32Exception){}
            return true;
        },IntPtr.Zero);
        return items;
    }
    public static void Focus(IntPtr h){if(IsIconic(h))ShowWindow(h,9);SetForegroundWindow(h);}
    public static bool TransferFocus(IntPtr current,IntPtr next){
        var foreground=GetForegroundWindow();
        if(foreground!=current)return foreground==next;
        if(SetForegroundWindow(next))return true;
        int pid;int ours=GetCurrentThreadId(),other=GetWindowThreadProcessId(current,out pid);
        if(other==ours)other=GetWindowThreadProcessId(next,out pid);
        if(other==0 || other==ours || !AttachThreadInput(ours,other,true))return false;
        try{return GetForegroundWindow()==current && SetForegroundWindow(next);}
        finally{AttachThreadInput(ours,other,false);}
    }
    public static void Decorate(IntPtr h,bool dark=false) {
        int on=dark?1:0,round=2;
        DwmSetWindowAttribute(h,20,ref on,4);
        DwmSetWindowAttribute(h,33,ref round,4);
    }
}
}

