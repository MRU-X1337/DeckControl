using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Teams and Discord output sessions. Only one application per query, serialized by Gate.
namespace DeckControl {
internal static class TeamsAudio
{
    const string None = "-1|0|none";
    const string Closed = "-1|0|closed";
    static readonly object Gate = new object();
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
        [PreserveSig] int SetMute(int muted, IntPtr context);
        [PreserveSig] int GetMute(out int muted);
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

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Entry {
        public uint size, usage; public int pid; public UIntPtr heap;
        public uint module, threads; public int parent, priority; public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string exe;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32First(IntPtr h,ref Entry e);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32Next(IntPtr h,ref Entry e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    delegate bool WindowVisitor(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visitor,IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [StructLayout(LayoutKind.Sequential)] struct Bounds {public int left,top,right,bottom;}
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Bounds rect);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int key,out int value,int size);
    // No title, text, account or message content is needed to detect an open window.
    static bool HasWindow(){
        bool found=false;
        EnumWindows(delegate(IntPtr hwnd,IntPtr unused){
            int pid,cloaked;
            GetWindowThreadProcessId(hwnd,out pid);
            if(!OwnsProcess(pid) || !IsWindowVisible(hwnd))return true;
            if((GetWindowLong(hwnd,-20)&0x80)!=0)return true; // WS_EX_TOOLWINDOW
            if(DwmGetWindowAttribute(hwnd,14,out cloaked,4)==0 && cloaked!=0)return true;
            Bounds rect;
            if(!IsIconic(hwnd) && (!GetWindowRect(hwnd,out rect) ||
                rect.right-rect.left<260 || rect.bottom-rect.top<150))return true;
            found=true;
            return false;
        },IntPtr.Zero);
        return found;
    }

    // Retain only the selected app and WebView2 ancestry. A different WebView2
    // host must never make this dial control another application's audio.
    static readonly HashSet<int> teamRoots = new HashSet<int>(), discordRoots = new HashSet<int>();
    static HashSet<int> roots { get {return discord?discordRoots:teamRoots;} }
    static readonly Dictionary<int,int> parents = new Dictionary<int,int>();
    static readonly Stopwatch age = new Stopwatch();
    static bool discord;
    static void AddProcess(int id,int parent,string name)
    {
        if(id<=0 || String.IsNullOrEmpty(name)) return;
        if(name.Equals("Discord.exe",StringComparison.OrdinalIgnoreCase)){
            discordRoots.Add(id);
            return;
        }
        if(name.Equals("ms-teams.exe",StringComparison.OrdinalIgnoreCase) ||
           name.Equals("Teams.exe",StringComparison.OrdinalIgnoreCase) ||
           name.Equals("msteams.exe",StringComparison.OrdinalIgnoreCase) ||
           name.Equals("teams2.exe",StringComparison.OrdinalIgnoreCase))
            teamRoots.Add(id);
        else if(name.Equals("msedgewebview2.exe",StringComparison.OrdinalIgnoreCase))
            parents[id]=parent;
    }
    static bool Refresh(bool writing)
    {
        if(!writing && age.IsRunning && age.ElapsedMilliseconds<1000) return true;
        age.Reset();
        discordRoots.Clear(); teamRoots.Clear(); parents.Clear();
        IntPtr snapshot=CreateToolhelp32Snapshot(2,0);
        if(snapshot==new IntPtr(-1)) return false;
        try {
            Entry item=new Entry {size=(uint)Marshal.SizeOf(typeof(Entry))};
            if(!Process32First(snapshot,ref item))return false;
            do {
                AddProcess(item.pid,item.parent,item.exe);
            } while(Process32Next(snapshot,ref item));
            age.Restart();
            return true;
        } finally { CloseHandle(snapshot); }
    }
    static bool OwnsProcess(int id)
    {
        for(int hops=0;hops<12 && id>0;hops++) {
            if(roots.Contains(id)) return true;
            if(discord || !parents.TryGetValue(id,out id)) break;
        }
        return false;
    }
    static void Release(object obj)
    {
        if(obj!=null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }
    sealed class Level {
        public object session;
        public int owner, muted, rank;
        public bool active;
        public float fraction;
        public string device;
    }
    static int SessionOwner(IControl session,out bool active)
    {
        int state,pid;
        active=false;
        // A shared or ambiguous session is never a permissible write target.
        if(session==null || session.IsSystemSoundsSession()!=1 ||
           session.GetState(out state)!=0 || (state!=1 && state!=0) ||
           session.GetProcessId(out pid)!=0 || !OwnsProcess(pid)) return 0;
        active=state==1;
        return pid;
    }
    static bool Read(IVolume volume, out float fraction, out int muted)
    {
        fraction=0; muted=0;
        return volume!=null && volume.GetMasterVolume(out fraction)==0 &&
            fraction>=0 && fraction<=1 && volume.GetMute(out muted)==0;
    }
    static void Inspect(IDevice device,string primary,List<Level> levels)
    {
        object manager=null;
        ISessions collection=null;
        try {
            string id;
            Guid iid=typeof(IManager).GUID;
            if(device.GetId(out id)!=0 || String.IsNullOrEmpty(id) ||
               device.Activate(ref iid,23,IntPtr.Zero,out manager)!=0 || manager==null) return;
            int count;
            if(((IManager)manager).GetSessionEnumerator(out collection)!=0 ||
               collection==null || collection.GetCount(out count)!=0) return;
            for(int i=0;i<count;i++) {
                object session=null;
                try {
                    if(collection.GetSession(i,out session)!=0) continue;
                    bool active;
                    int pid=SessionOwner(session as IControl,out active);
                    if(pid==0) continue;
                    float fraction; int muted;
                    if(!Read(session as IVolume,out fraction,out muted)) continue;
                    levels.Add(new Level {
                        session=session,owner=pid,device=id,muted=muted,fraction=fraction,active=active,
                        rank=(id==primary?2:0)+(roots.Contains(pid)?1:0)
                    });
                    session=null;
                } catch(COMException) {} catch(InvalidCastException) {}
                finally { Release(session); }
            }
        } finally { Release(collection); Release(manager); }
    }
    static int Percent(float fraction)
    {
        return (int)Math.Round(fraction*100f,MidpointRounding.AwayFromZero);
    }
    static Level Best(List<Level> levels)
    {
        Level best=null;
        foreach(Level level in levels)
            if(best==null || (level.active && !best.active) ||
               (level.active==best.active && level.rank>best.rank)) best=level;
        return best;
    }
    static string Apply(List<Level> levels,int ticks,bool toggle,bool visible=true)
    {
        Level best=Best(levels);
        // A dormant chat session may outlive the window. Keep a tray-only
        // app launchable and never write to its idle session while hidden.
        if(!visible && (best==null || !best.active)) return Closed;
        if(best==null) return None;
        if(ticks!=0 || toggle) {
            // Use one communications output. For linked sessions derive
            // changes from the initial snapshot so they are applied once.
            int mute=best.muted==0?1:0;
            ticks=Math.Max(-100,Math.Min(100,ticks));
            foreach(Level level in levels) {
                if(level.device!=best.device || level.active!=best.active) continue;
                bool active;
                if(SessionOwner(level.session as IControl,out active)!=level.owner || active!=level.active) {
                    if(level==best) return None;
                    continue;
                }
                IVolume volume=(IVolume)level.session;
                float fraction; int muted;
                if(!Read(volume,out fraction,out muted)) {
                    if(level==best) return None;
                    continue;
                }
                if(ticks!=0 && fraction==level.fraction) {
                    int next=Math.Max(0,Math.Min(100,Percent(fraction)+ticks));
                    if(volume.SetMasterVolume(next/100f,IntPtr.Zero)!=0 && level==best) return None;
                }
                if(toggle && muted==level.muted && muted!=mute &&
                   volume.SetMute(mute,IntPtr.Zero)!=0 && level==best) return None;
            }
            if(!Read(best.session as IVolume,out best.fraction,out best.muted)) return None;
        }
        return Percent(best.fraction).ToString(System.Globalization.CultureInfo.InvariantCulture)+
            (best.muted==0?"|0|":"|1|")+(discord?"discord":"teams");
    }
    // Only an explicit rotation arms a deferred write. Neither the seed nor
    // the last observed Windows level is a target until the user turns.
    static string PresetFile(string name){
        return Path.Combine(StoreProfile.Data,name+"-preset.txt");
    }
    sealed class Preset {
        internal readonly string path;
        internal readonly Stopwatch lastCheck=new Stopwatch();
        internal int seed,pending=-1;
        internal bool loaded;
        internal Preset(string path,int initial){this.path=path;seed=initial;}
    }
    static readonly Preset teamsState=new Preset(PresetFile("teams"),50);
    static readonly Preset discordState=new Preset(PresetFile("discord"),100);
    static Preset currentApp {get{return discord?discordState:teamsState;}}
    static string presetPath {get{return currentApp.path;}}
    static int seed {get{return currentApp.seed;}set{currentApp.seed=value;}}
    static int pending {get{return currentApp.pending;}set{currentApp.pending=value;}}
    static void SavePreset(){
        if(presetPath==null)return;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(presetPath));
            File.WriteAllText(presetPath,seed+"|"+pending);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static void Restore(string encoded){
        string[] fields=encoded.Split('|');
        int previous,target;
        if((fields.Length!=2 && fields.Length!=3) ||
           !int.TryParse(fields[0],out previous) || previous<0 || previous>100 ||
           !int.TryParse(fields[1],out target) || target< -1 || target>100)return;
        // Accept an existing three-field choice only while it is still valid.
        long oldExpiry;
        if(fields.Length==3 && (!long.TryParse(fields[2],out oldExpiry) ||
           (target>=0 && oldExpiry<=DateTime.UtcNow.Ticks)))return;
        seed=previous;
        pending=target;
    }
    static void LoadPreset(){
        if(currentApp.loaded)return;
        currentApp.loaded=true;
        try{
            if(presetPath!=null && File.Exists(presetPath))Restore(File.ReadAllText(presetPath));
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static int Adjust(int level,int ticks){return Math.Max(0,Math.Min(100,level+Math.Max(-100,Math.Min(100,ticks))));}
    static string Choose(int ticks){
        if(ticks!=0){
            pending=Adjust(pending>=0?pending:seed,ticks);
            SavePreset();
        }
        return (pending>=0?pending:seed)+"|0|preset";
    }
    static string ChatResult(List<Level> levels,int ticks,bool toggle,bool visible){
        LoadPreset();
        Level best=Best(levels);
        // Discord's idle, single-owner Windows session has a real, adjustable
        // level. Keep Teams' existing staging behavior, and never apply a
        // no-session preset to a stale idle endpoint.
        if(best==null || (!best.active && (!discord || pending>=0))){
            if(!visible)return Closed;
            if(best!=null)seed=Percent(best.fraction);
            // A press when there is no session can still bring the app forward.
            if(toggle && ticks==0)return None;
            if(best==null || pending>=0 || ticks!=0)return Choose(ticks);
        }
        if(best.active && pending>=0){
            // Use one absolute adjustment, not a delta against a fresh call.
            // Keep the mute bit unchanged and ignore all other sessions.
            bool active;
            if(SessionOwner(best.session as IControl,out active)!=best.owner || !active)return None;
            IVolume volume=best.session as IVolume;
            float current;int mute;
            if(!Read(volume,out current,out mute) || current!=best.fraction)return None;
            int desired=Adjust(pending,ticks);
            if(Percent(current)!=desired && volume.SetMasterVolume(desired/100f,IntPtr.Zero)!=0)return None;
            pending=-1;seed=desired;SavePreset();
            if(!Read(volume,out best.fraction,out best.muted))return None;
            ticks=0;toggle=false;
        }
        string value=Apply(levels,ticks,toggle,visible);
        if(value!=None && value!=Closed){
            int measured=Percent(best.fraction);
            if(measured!=seed){
                seed=measured;
                if(discord)SavePreset();
            }
        }
        return value;
    }
    internal static bool CanToggle(bool dc,bool playing,bool hasSession,bool staged){
        return playing || (dc && hasSession && !staged);
    }
    static string Run(int ticks,bool toggle,bool pendingOnly=false,bool probe=false,AudioWindow active=null)
    {
        if(!Refresh(ticks!=0 || toggle || probe))return None;
        if(roots.Count==0) return Closed;
        IDevices devices=null;
        ICollection outputs=null;
        IDevice main=null;
        var levels=new List<Level>();
        try {
            devices=OpenPrivateEnumerator();
            string primary=null;
            // Windows communications device, with custom Teams routing
            // supported by examining every active render endpoint.
            if(devices.GetDefaultAudioEndpoint(0,2,out main)==0 && main!=null) main.GetId(out primary);
            uint count;
            if(devices.EnumAudioEndpoints(0,1,out outputs)!=0 || outputs==null ||
               outputs.GetCount(out count)!=0)return None;
            for(uint i=0;i<count;i++) {
                IDevice device=null;
                try {
                    if(outputs.Item(i,out device)==0 && device!=null) Inspect(device,primary,levels);
                } catch(COMException) {} catch(InvalidCastException) {}
                finally { Release(device); }
            }
            bool playing=levels.Exists(level=>level.active);
            if(pendingOnly && !playing)return None;
            // A press on a fixed dial opens a hidden or silent client.
            // Discord's idle session is still adjustable unless a preset is
            // pending. An active but muted call must always remain adjustable.
            if(probe){
                LoadPreset();
                if(!CanToggle(discord,playing,levels.Count>0,pending>=0))return Closed;
            }
            bool visible=playing || HasWindow();
            if(probe)return visible?None:Closed;
            // Revalidate the process tree immediately before a deferred write.
            if(playing && pending>=0 && ticks==0 && !toggle && !Refresh(true))return None;
            if(active!=null && !active.IsCurrent())return None;
            return ChatResult(levels,ticks,toggle,visible);
        } finally {
            foreach(Level level in levels) Release(level.session);
            Release(outputs); Release(main); Release(devices);
        }
    }
    static void CheckPending(bool forDiscord){
        discord=forDiscord;
        LoadPreset();
        var clock=currentApp.lastCheck;
        if(pending<0 || (clock.IsRunning && clock.ElapsedMilliseconds<400))return;
        clock.Restart();
        try {Run(0,false,true);} catch(Exception){}
    }
    public static void PollPending(bool queryingTeams=false,bool queryingDiscord=false){
        lock(Gate){
            bool previous=discord;
            try {
                if(!queryingTeams)CheckPending(false);
                if(!queryingDiscord)CheckPending(true);
            }
            finally {discord=previous;}
        }
    }
    internal static bool IsClosed(bool forDiscord){
        lock(Gate){
            discord=forDiscord;
            try{return Run(0,false,false,true)==Closed;}
            catch(Exception){return false;}
        }
    }
    internal static string Query(int ticks,bool toggle,bool forDiscord=false,AudioWindow active=null){
        lock(Gate){
            discord=forDiscord;
            try{
                currentApp.lastCheck.Restart();LoadPreset();
                return Run(ticks,toggle,false,false,active);
            }catch(Exception){return None;}
        }
    }
}

}
