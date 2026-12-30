using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Spotify's own volume slider and its Windows audio session share a target.
namespace DeckControl {
internal static class SpotifySlider {
    internal static void Reset() {
        owner=IntPtr.Zero; selected=null; wanted=-1; retry=settle=0; unmute=0;
        restored=false; route=""; unavailable=None; SpotifyMixer.Reset();
    }
    static object selected;
    static IntPtr owner;
    static int processId,unmute;
    static int wanted=-1;
    static long settle;
    static long retry;
    const string None="-1|0|none";
    static string unavailable=None;
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w,System.Text.StringBuilder dst,int count);
    [DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr w,Point p,uint flags);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr w,ref Point p);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpi);
    static string ClassName(IntPtr w){var b=new System.Text.StringBuilder(100);GetClassName(w,b,100);return b.ToString();}
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr w);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr w,out ClientRect rect);
    [DllImport("user32.dll")] static extern ushort GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr w,uint message,IntPtr keys,IntPtr pos,uint options,uint timeout,out IntPtr result);
    [StructLayout(LayoutKind.Sequential)] struct ClientRect {public int left,top,right,bottom;}
    [StructLayout(LayoutKind.Sequential)] struct GuiInfo {
        public int size,flags;
        public IntPtr active,focus,capture,menuOwner,moveSize,caret;
        public ClientRect caretRect;
    }
    internal static bool PointerFree(bool queryOk,int flags,IntPtr capture,int keys) {
        // GUI_INMOVESIZE, GUI_INMENUMODE, GUI_SYSTEMMENUMODE, GUI_POPUPMENUMODE.
        return queryOk && (flags&0x1e)==0 && capture==IntPtr.Zero && (keys&0x8000)==0;
    }
    static bool CanAdjust() {
        int pid;
        uint thread=GetWindowThreadProcessId(owner,out pid);
        if(thread==0 || pid!=processId)return false;
        GuiInfo state=new GuiInfo{size=Marshal.SizeOf(typeof(GuiInfo))};
        bool ok=GetGUIThreadInfo(thread,ref state);
        int buttons=GetAsyncKeyState(1)|GetAsyncKeyState(2)|GetAsyncKeyState(4)|GetAsyncKeyState(5)|GetAsyncKeyState(6);
        return PointerFree(ok,state.flags,state.capture,buttons);
    }
    internal static RectangleF ResolveBar(RectangleF anchor,RectangleF bar,RectangleF control) {
        if(anchor.Width<=0 || anchor.Width>5 || anchor.Height<=0 || anchor.Height>5 ||
           bar.Width<80 || bar.Width>360 || bar.Height<7 || bar.Height>48 ||
           bar.Width/bar.Height<4 || bar.Width/bar.Height>15 ||
           Math.Abs(anchor.Right-bar.Left)>4 || Math.Abs(anchor.Bottom-bar.Top)>4 ||
           Math.Abs(control.Right-bar.Right)>4 || Math.Abs(control.Top+control.Height/2-bar.Top-bar.Height/2)>4 ||
           control.Width-bar.Width<16 || control.Width-bar.Width>110 || !control.Contains(bar))return RectangleF.Empty;
        return bar;
    }
    internal static int Offset(int width,int target) {
        return Math.Min(width-1,Math.Max(1,(int)Math.Round(width*target/100.0,MidpointRounding.AwayFromZero)));
    }
    // Address Spotify's own Chromium widget. Never move the pointer, activate
    // windows or simulate a desktop-wide click. Fail closed if its layout changes.
    static bool SetBar(object node,int target,IntPtr focused,out bool attempted){
        attempted=false;
        if(!Valid() || target<1 || target>99 || !IsWindowVisible(owner) || !IsWindowEnabled(owner) ||
           IsIconic(owner) || ClassName(owner)!="Chrome_WidgetWin_1")return false;
        IntPtr old=SetThreadDpiAwarenessContext(new IntPtr(-4));
        if(old==IntPtr.Zero)return false;
        try{
            RectangleF bar=RailAutomation.VolumeBar(node);
            if(bar.IsEmpty)return false;
            var pt=new Point((int)bar.X+Offset((int)bar.Width,target),(int)(bar.Y+bar.Height/2));
            ClientRect client;
            if(!ScreenToClient(owner,ref pt) || !GetClientRect(owner,out client) ||
               pt.X<client.right/2 || pt.X>=client.right || pt.Y<client.bottom-12*bar.Height ||
               pt.Y>=client.bottom || pt.X>32767 || pt.Y>32767)return false;
            IntPtr child=ChildWindowFromPointEx(owner,pt,3);
            int pid;
            if(child==IntPtr.Zero || ClassName(child)!="Chrome_RenderWidgetHostHWND" ||
               GetWindowThreadProcessId(child,out pid)==0 || pid!=processId ||
               !Valid() || (focused!=IntPtr.Zero && GetForegroundWindow()!=focused) ||
               !CanAdjust())return false;

            IntPtr point=new IntPtr((pt.Y<<16)|pt.X), result;
            IntPtr down=IntPtr.Zero,up=IntPtr.Zero;
            // Always pair the widget messages, even after a timeout. No desktop
            // input, cursor positioning, capture override or window activation.
            attempted=true;
            try{down=SendMessageTimeout(owner,0x201,new IntPtr(1),point,0x22,40,out result);}
            finally{if(Valid())up=SendMessageTimeout(owner,0x202,IntPtr.Zero,point,0x22,40,out result);}
            return down!=IntPtr.Zero && up!=IntPtr.Zero;
        }catch(Exception){return false;}
        finally{SetThreadDpiAwarenessContext(old);}
    }
    internal static int Target(int current,int ticks){
        int value=Math.Max(0,Math.Min(100,current));
        int end=Math.Min(100,Math.Abs(Math.Max(-100,ticks)));
        int threshold=StoreProfile.Personal?StoreProfile.User.FineUntil:0;
        int step=StoreProfile.Personal?StoreProfile.User.VolumeStep:2;
        for(int i=0;i<end;i++)
            value=ticks>0?Math.Min(100,value+(value<threshold?1:step)):
                value<=threshold?Math.Max(0,value-1):Math.Max(threshold,value-step);
        return value;
    }
    internal static bool IsVolume(string name){
        return Regex.IsMatch(name??"", @"(?:^|\W)(?:volume|lautstärke|lautstaerke)(?:\W|$)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }
    static bool Valid() {
        int id;
        return selected!=null && owner!=IntPtr.Zero && GetWindowThreadProcessId(owner,out id)!=0 && id==processId;
    }
    static object Find(){
        if(Valid())return selected;
        owner=IntPtr.Zero;selected=null;unmute=0;wanted=-1;restored=false;settle=0;
        unavailable=None;
        var apps=Process.GetProcessesByName("Spotify");
        try{
            int session;
            using(var here=Process.GetCurrentProcess())session=here.SessionId;
            bool running=false;
            foreach(var p in apps)try{
                if(p.SessionId!=session)continue;
                running=true;
                IntPtr hwnd=p.MainWindowHandle;
                if(hwnd==IntPtr.Zero)continue;
                object root=RailAutomation.Root(hwnd);
                if(root==null)continue;
                object candidate=null;
                foreach(var el in RailAutomation.Sliders(root)){
                    if(!IsVolume(RailAutomation.Name(el)))continue;
                    object range=RailAutomation.Range(el);
                    if(range==null)continue;
                    double min,max;
                    bool readOnly;
                    if(Get(range,out min,out max,out readOnly)<0 || readOnly)continue;
                    if(candidate!=null)return null;
                    candidate=el;
                }
                if(candidate!=null){
                    selected=candidate;owner=hwnd;processId=p.Id;
                    return selected;
                }
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            if(!running)unavailable="-1|0|closed";
        }finally{foreach(var p in apps)p.Dispose();}
        return null;
    }
    static int Get(object pattern,out double min,out double max,out bool readOnly){
        object info=pattern.GetType().GetProperty("Current").GetValue(pattern,null);
        var type=info.GetType();
        min=(double)type.GetProperty("Minimum").GetValue(info,null);
        max=(double)type.GetProperty("Maximum").GetValue(info,null);
        readOnly=(bool)type.GetProperty("IsReadOnly").GetValue(info,null);
        double value=(double)type.GetProperty("Value").GetValue(info,null);
        if(min!=0 || (max!=1 && max!=100) || !(value>=min && value<=max))return -1;
        return (int)Math.Round(value*100/max,MidpointRounding.AwayFromZero);
    }
    static bool restored;
    static string route="";
    static int grid=10;
    internal static int Reconcile(int observed,int target,int step,bool settling){
        if(target<0 || target>100)return observed;
        return settling || Math.Abs(observed-target)<=step/2.0+0.6 ? target : observed;
    }
    static string Result(int value) {
        return value+"|"+(value==0 && unmute>0?"1":"0")+"|spotify";
    }
    internal static string Query(int ticks,bool toggle,IntPtr focused){
        bool write=ticks!=0 || toggle;
        if(!write && Stopwatch.GetTimestamp()<retry)return unavailable;
        try{
            var node=Find();
            if(node==null){
                retry=Stopwatch.GetTimestamp()+2*Stopwatch.Frequency;
                return unavailable;
            }
            var pattern=RailAutomation.Range(node);
            double min,max;
            bool ro;
            int observed=Get(pattern,out min,out max,out ro);
            if(observed<0)throw new InvalidOperationException();
            if(!restored){
                restored=true;
                var info=pattern.GetType().GetProperty("Current").GetValue(pattern,null);
                var small=(double)info.GetType().GetProperty("SmallChange").GetValue(info,null);
                grid=(small>0 && small<=max/2)?Math.Max(1,Math.Min(10,(int)Math.Round(small*100/max))):1;
                // Keep a fine position across worker restarts only when the
                // Windows session agrees with the Spotify accessibility step.
                int saved=SpotifyMixer.Read();
                if(saved>0 && saved%grid!=0){
                    if(Math.Abs(observed-saved)<=grid/2.0+0.6){wanted=saved;route="restored";}
                    else if(saved<grid && observed==grid){wanted=saved;route="rounded-restored";}
                }
            }
            bool settling=Stopwatch.GetTimestamp()<settle;
            int value=(wanted>0 && wanted<grid && observed==grid && route.StartsWith("rounded"))
                ?wanted:Reconcile(observed,wanted,grid,settling);
            if(!settling && wanted>=0 && value!=wanted)wanted=-1;
            if(write){
                if(ro || !Valid() || !IsVolume(RailAutomation.Name(node)) || !CanAdjust())return None;
                if(focused!=IntPtr.Zero && GetForegroundWindow()!=focused)return None;
                int next=Target(value,ticks);
                if(toggle){
                    if(value>0){unmute=value;next=0;}
                    else if(unmute>0)next=unmute;
                    else return Result(0);
                }
                // No sleeps and no write-back during polling. Both dials share
                // this integer, so rounding in Spotify cannot swallow detents.
                bool bar=false,attempted=false;
                if(grid>1 && next%grid!=0)bar=SetBar(node,next,focused,out attempted);
                if(!bar){
                    // A timed-out UI message may already have taken effect.
                    // Never follow it with a second gesture or a mixer write.
                    if(attempted || !CanAdjust())return None;
                    if(focused!=IntPtr.Zero && GetForegroundWindow()!=focused)return None;
                    if(!Valid())return None;
                    int step=grid<=1?next:(int)Math.Round(next/(double)grid,MidpointRounding.AwayFromZero)*grid;
                    if(next>0 && step==0)step=grid;
                    step=Math.Max(0,Math.Min(100,step));
                    if(observed!=step || settling || next%grid==0)
                        pattern.GetType().GetMethod("SetValue").Invoke(pattern,new object[]{step*max/100.0});
                }
                SpotifyMixer.Apply(next);

                route=bar?"bar":next%grid==0?"range":"rounded";
                wanted=next;settle=Stopwatch.GetTimestamp()+Stopwatch.Frequency/4;
                value=next;
            }
            retry=0;
            return Result(value);
        }catch(Exception){
            selected=null;unavailable=None;retry=Stopwatch.GetTimestamp()+Stopwatch.Frequency;
            return None;
        }
    }
}

// Only ISimpleAudioVolume on an unambiguous Spotify.exe session.
// Called by the serialized dial worker. Polling and discovery never write.
internal static class SpotifyMixer
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDevices {}
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevices {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out ICollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICollection {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice {
        [PreserveSig] int Activate(ref Guid iid, uint clsctx, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint flags, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IManager {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out ISessions sessions);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISessions {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IControl {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr s);
        [PreserveSig] int SetDisplayName(IntPtr s, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr s);
        [PreserveSig] int SetIconPath(IntPtr s, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr listener);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr listener);
        [PreserveSig] int GetSessionIdentifier(out IntPtr s);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr s);
        [PreserveSig] int GetProcessId(out int pid);
        [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVolume {
        [PreserveSig] int SetMasterVolume(float fraction, IntPtr context);
        [PreserveSig] int GetMasterVolume(out float fraction);
    }

    // The other audio helpers in this process use their own COM wrappers.
    [DllImport("ole32.dll", ExactSpelling=true)]
    static extern int CoCreateInstance(ref Guid clsid,IntPtr outer,uint context,ref Guid iid,out IntPtr result);
    static IDevices OpenPrivateEnumerator()
    {
        Guid clsid=typeof(MMDevices).GUID, iid=typeof(IDevices).GUID;
        IntPtr raw;
        int hr=CoCreateInstance(ref clsid,IntPtr.Zero,1,ref iid,out raw);
        if(hr<0) Marshal.ThrowExceptionForHR(hr);
        if(raw==IntPtr.Zero) throw new COMException("No device enumerator");
        try { return (IDevices)Marshal.GetUniqueObjectForIUnknown(raw); }
        finally { Marshal.Release(raw); }
    }
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder name,ref int length);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int pid,out int session);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static int LocalSession() {
        using(var p=Process.GetCurrentProcess())return p.SessionId;
    }
    static bool Match(string path,int actual,int expected) {
        return actual>=0 && actual==expected && path!=null &&
            path.EndsWith(@"\Spotify.exe",StringComparison.OrdinalIgnoreCase);
    }
    static bool Spotify(int pid) {
        if(pid<=0)return false;
        IntPtr handle=OpenProcess(0x1000,false,pid);
        if(handle==IntPtr.Zero)return false;
        try {
            int session;
            var name=new StringBuilder(1024);
            int length=name.Capacity;
            return ProcessIdToSessionId(pid,out session) &&
                QueryFullProcessImageName(handle,0,name,ref length) &&
                Match(name.ToString(),session,local);
        } finally {CloseHandle(handle);}
    }
    static readonly int local=LocalSession();
    static readonly object gate=new object();
    static readonly Stopwatch age=new Stopwatch();
    sealed class Route {
        internal object instance;
        internal string device;
        internal bool primary;
        internal int owner;
    }
    static readonly List<Route> routes=new List<Route>();
    static void Release(object instance) {
        if(instance!=null && Marshal.IsComObject(instance))Marshal.ReleaseComObject(instance);
    }
    public static void Reset() {
        lock(gate) {
            age.Reset();
            foreach(Route r in routes)Release(r.instance);
            routes.Clear();
        }
    }

    // IsSystemSoundsSession must be S_FALSE. Reject multi-process sessions
    // (GetProcessId returns a nonzero success code), expired and stale owners.
    static int Owner(object instance,out bool active) {
        var control=instance as IControl;
        int pid,state;
        active=false;
        if(control==null || control.IsSystemSoundsSession()!=1 ||
           control.GetState(out state)!=0 || (state!=0 && state!=1) ||
           control.GetProcessId(out pid)!=0 || pid<=0)return 0;
        active=state==1;
        return pid;
    }
    static void Inspect(IDevice device,string primary) {
        object manager=null;
        ISessions sessions=null;
        try {
            string id;
            Guid iid=typeof(IManager).GUID;
            if(device.GetId(out id)!=0 || String.IsNullOrEmpty(id) ||
               device.Activate(ref iid,23,IntPtr.Zero,out manager)!=0 || manager==null)return;
            int count;
            if(((IManager)manager).GetSessionEnumerator(out sessions)!=0 ||
               sessions==null || sessions.GetCount(out count)!=0)return;
            for(int i=0;i<count;i++) {
                object obj=null;
                try {
                    if(sessions.GetSession(i,out obj)!=0 || !(obj is IVolume))continue;
                    bool active;
                    int pid=Owner(obj,out active);
                    if(!Spotify(pid))continue;
                    routes.Add(new Route{instance=obj,owner=pid,device=id,primary=id==primary});
                    obj=null;
                }catch(COMException){}finally{Release(obj);}
            }
        }finally{Release(sessions);Release(manager);}
    }
    static void Refresh() {
        // Reuse the matching sessions during a burst, re-checking ownership
        // for every dial operation. An empty cache has a short retry interval.
        if(age.IsRunning && age.ElapsedMilliseconds<(routes.Count==0?120:850))return;
        Reset();
        IDevices devices=null;
        IDevice main=null;
        ICollection outputs=null;
        try {
            devices=OpenPrivateEnumerator();
            string primary=null;
            if(devices.GetDefaultAudioEndpoint(0,1,out main)==0 && main!=null)main.GetId(out primary);
            uint count;
            if(devices.EnumAudioEndpoints(0,1,out outputs)!=0 || outputs==null ||
               outputs.GetCount(out count)!=0)return;
            for(uint i=0;i<count;i++) {
                IDevice device=null;
                try {
                    if(outputs.Item(i,out device)==0 && device!=null)Inspect(device,primary);
                }catch(COMException){}finally{Release(device);}
            }
            age.Restart();
        }finally{Release(outputs);Release(main);Release(devices);}
    }
    static int Get(IVolume volume) {
        float value;
        if(volume==null || volume.GetMasterVolume(out value)!=0 || !(value>=0 && value<=1))return -1;
        return (int)Math.Round(value*100f,MidpointRounding.AwayFromZero);
    }
    static int Transfer(List<Route> items,Func<int,bool> matches,int target) {
        if(target< -1 || target>100)return -1;
        int rank=-1;
        Route best=null;
        foreach(Route r in items) {
            bool active;
            if(r.owner<=0 || Owner(r.instance,out active)!=r.owner || !matches(r.owner) ||
               Get(r.instance as IVolume)<0)continue;
            int score=(active?2:0)+(r.primary?1:0);
            if(score>rank){rank=score;best=r;}
        }
        if(best==null)return -1;
        if(target<0)return Get(best.instance as IVolume);
        // Absolute values avoid double steps when Windows links sessions.
        bool verified=false;
        foreach(Route r in items) {
            bool active;
            if(r.device!=best.device || r.owner<=0 || Owner(r.instance,out active)!=r.owner ||
               !matches(r.owner))continue;
            var volume=r.instance as IVolume;
            int level=Get(volume);
            if(level<0)continue;
            if(level!=target && volume.SetMasterVolume(target/100f,IntPtr.Zero)!=0)continue;
            if(r==best)verified=Get(volume)==target;
        }
        return verified?target:-1;
    }
    static int Run(int target) {
        lock(gate) {
            try {
                Refresh();
                int value=Transfer(routes,Spotify,target);
                if(value<0 && routes.Count!=0)Reset();
                return value;
            }catch(Exception){Reset();return -1;}
        }
    }
    public static int Read(){return Run(-1);}
    public static bool Apply(int target){return target>=0 && target<=100 && Run(target)==target;}
}

}
