using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeckControl
{
// All COM objects are created, queried and released on the same MTA audio worker.
// Lookup and controls are separate: only Change() can alter a session.
internal sealed class AudioMixer : IDisposable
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
        [PreserveSig] int SetMute(int muted, IntPtr context);
        [PreserveSig] int GetMute(out int muted);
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

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEndpoint {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr sink);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr sink);
        [PreserveSig] int GetChannelCount(out uint channels);
        [PreserveSig] int SetMasterVolumeLevel(float db, IntPtr context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fraction, IntPtr context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float fraction);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, IntPtr context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float fraction, IntPtr context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float fraction);
        [PreserveSig] int SetMute(int muted, IntPtr context);
        [PreserveSig] int GetMute(out int muted);
    }


    class Session {
        internal object Instance;
        internal string Output;
        internal bool Primary,System;
        internal int Owner;
        internal string OwnerName;
        internal int Rank,Mute;
        internal float Fraction;
    }

    IDevices devices;
    IEndpoint master;
    string defaultId;
    readonly Stopwatch endpointAge=new Stopwatch();
    readonly Stopwatch sessionsAge=new Stopwatch();
    readonly List<Session> sessions=new List<Session>();
    readonly Dictionary<int,Entry> processes=new Dictionary<int,Entry>();
    readonly List<Session> adjustment=new List<Session>();

    static void Release(object obj) {
        if(obj!=null && Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);
    }
    void ClearSessions() {
        adjustment.Clear();
        foreach(var s in sessions)Release(s.Instance);
        sessions.Clear();
        sessionsAge.Reset();
        processes.Clear();
    }
    public void Dispose() {
        ClearSessions();
        Release(master);
        master=null;
        Release(devices);
        devices=null;
        defaultId=null;
        endpointAge.Reset();
    }

    // One snapshot for all playback outputs and all dials. WebView2 belongs
    // to the nearest host, not to whichever other WebView has audio playing.
    void ReadOwners() {
        IntPtr h=CreateToolhelp32Snapshot(2,0);
        if(h==new IntPtr(-1))return;
        try {
            Entry item=new Entry {size=(uint)Marshal.SizeOf(typeof(Entry))};
            if(Process32First(h,ref item))do {
                string name=item.exe??"";
                if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
                item.exe=name.ToLowerInvariant();
                processes[item.pid]=item;
            } while(Process32Next(h,ref item));
        } finally {CloseHandle(h);}
    }
    string ResolveOwner(int pid) {
        Entry entry;
        for(int hops=0;hops<10 && processes.TryGetValue(pid,out entry);hops++) {
            if(entry.exe!="msedgewebview2")return entry.exe;
            pid=entry.parent;
        }
        return "";
    }

    void BindMaster(bool writing) {
        if(!writing && endpointAge.IsRunning && endpointAge.ElapsedMilliseconds<1200)return;
        if(devices==null)devices=(IDevices)new MMDevices();
        IDevice primary=null;
        try {
            string id=null;
            if(devices.GetDefaultAudioEndpoint(0,1,out primary)>=0 && primary!=null)primary.GetId(out id);
            if(id!=defaultId || master==null) {
                defaultId=id;
                Release(master);
                master=null;
                sessionsAge.Reset();
                if(id!=null) {
                    var iid=typeof(IEndpoint).GUID;
                    object obj;
                    if(primary.Activate(ref iid,23,IntPtr.Zero,out obj)>=0 && obj!=null) {
                        master=obj as IEndpoint;
                        if(master==null)Release(obj);
                    }
                }
            }
            endpointAge.Restart();
        } finally {Release(primary);}
    }
    void ReadOutput(IDevice device) {
        object manager=null;
        ISessions collection=null;
        try {
            string id;
            Guid iid=typeof(IManager).GUID;
            if(device.GetId(out id)<0 || device.Activate(ref iid,23,IntPtr.Zero,out manager)<0)return;
            int count;
            if(((IManager)manager).GetSessionEnumerator(out collection)<0 || collection.GetCount(out count)<0)return;
            bool primary=String.Equals(defaultId,id,StringComparison.OrdinalIgnoreCase);
            for(int i=0;i<count;i++) {
                object obj=null;
                try {
                    if(collection.GetSession(i,out obj)<0 || obj==null)continue;
                    IControl control=obj as IControl;
                    if(control==null || !(obj is IVolume))continue;
                    int kind=control.IsSystemSoundsSession();
                    int owner=0;
                    if(kind<0 || (kind!=0 && (control.GetProcessId(out owner)<0 || owner<=0)))continue;
                    sessions.Add(new Session {Instance=obj, Output=id, Primary=primary, System=kind==0,
                                              Owner=owner, OwnerName=ResolveOwner(owner)});
                    obj=null;
                } catch(COMException) {} catch(InvalidCastException) {}
                finally {Release(obj);}
            }
        } finally {Release(collection);Release(manager);}
    }

    // Keep controls between polls. Always re-check the endpoint before a
    // button command and refresh topology at the start of a new rotation.
    void BindSessions(bool writing) {
        if(sessionsAge.IsRunning && sessionsAge.ElapsedMilliseconds<(writing?350:1600))return;
        ClearSessions();
        ICollection outputs=null;
        try {
            uint count;
            if(devices.EnumAudioEndpoints(0,1,out outputs)<0 || outputs.GetCount(out count)<0)return;
            if(count>0)ReadOwners();
            for(uint i=0;i<count;i++) {
                IDevice device=null;
                try {
                    if(outputs.Item(i,out device)>=0 && device!=null)ReadOutput(device);
                } catch(COMException) {} catch(InvalidCastException) {}
                finally {Release(device);}
            }
            sessionsAge.Restart();
        } finally {
            processes.Clear();
            Release(outputs);
        }
    }

    internal static bool Matches(int dial,string name,int owner,int currentPid,string currentName,bool system) {
        if(dial==1)return !system && name=="spotify";
        if(dial==2)return !system && (name=="discord" || name=="discordptb" || name=="discordcanary");
        if(dial!=3 || currentPid<=0)return false;
        if(system)return true;
        return owner==currentPid || (name!="" && name==currentName && name!="msedgewebview2");
    }
    Session Select(int dial,AudioWindow target,bool writing) {
        adjustment.Clear();
        Session best=null;
        foreach(var s in sessions) {
            if(!Matches(dial,s.OwnerName,s.Owner,target.Pid,target.ProcessName,s.System))continue;
            try {
                int state;
                if(((IControl)s.Instance).GetState(out state)<0 || state==2)continue;
                int exact=(dial==3 && s.Owner==target.Pid)?2:0;
                s.Rank=s.System?(s.Primary?2:1):(8+(state==1?4:0)+exact+(s.Primary?1:0));
                if(!writing && best!=null && s.Rank<=best.Rank)continue;
                var v=(IVolume)s.Instance;
                if(v.GetMasterVolume(out s.Fraction)<0 || v.GetMute(out s.Mute)<0)continue;
                if(best==null || s.Rank>best.Rank)best=s;
                if(writing)adjustment.Add(s);
            } catch(COMException) {}
        }
        return best;
    }
    internal static int Percent(float fraction) {
        return (int)Math.Round(Math.Min(1f,Math.Max(0f,fraction))*100f,MidpointRounding.AwayFromZero);
    }
    internal static float Step(int dial,float fraction,int ticks) {
        double factor=(dial==0 ? 0.02 : dial==3 ? 0.01 : 0.05);
        return (float)Math.Min(1.0,Math.Max(0.0,fraction+ticks*factor));
    }

    internal void Read(int dial,AudioWindow active,AudioInfo info) {
        BindMaster(false);
        float fraction;
        int muted;
        if(dial==0) {
            if(master==null)return;
            if(master.GetMasterVolumeLevelScalar(out fraction)<0 || master.GetMute(out muted)<0) {
                Dispose();
                return;
            }
        } else {
            BindSessions(false);
            Session s=Select(dial,active,false);
            if(s==null)return;
            fraction=s.Fraction;
            muted=s.Mute;
        }
        info.Available=true;
        info.Volume=Percent(fraction);
        info.Muted=muted!=0;
    }
    internal void Change(int dial,AudioWindow active,int ticks,bool toggle) {
        BindMaster(true);
        if(dial==0) {
            if(master==null)return;
            float fraction;
            int muted;
            if(ticks!=0 && master.GetMasterVolumeLevelScalar(out fraction)>=0) {
                float next=Step(0,fraction,ticks);
                if(next!=fraction && master.SetMasterVolumeLevelScalar(next,IntPtr.Zero)<0)Dispose();
            }
            if(toggle && master!=null && master.GetMute(out muted)>=0 && master.SetMute(muted==0?1:0,IntPtr.Zero)<0)
                Dispose();
            return;
        }
        BindSessions(true);
        Session best=Select(dial,active,true);
        if(best==null || (dial==3 && !active.IsCurrent()))return;
        // The level snapshots predate all writes so linked sessions do not
        // receive a duplicate delta. Never change unrelated output devices.
        int nextMute=best.Mute==0?1:0;
        foreach(Session s in adjustment) {
            if(s.System!=best.System || s.Output!=best.Output || (s.System && s!=best))continue;
            if(dial==2 && s.OwnerName!=best.OwnerName)continue;
            IVolume v=(IVolume)s.Instance;
            if(ticks!=0 && v.SetMasterVolume(Step(dial,s.Fraction,ticks),IntPtr.Zero)<0)sessionsAge.Reset();
            if(toggle && v.SetMute(nextMute,IntPtr.Zero)<0)sessionsAge.Reset();
        }
    }
}
}
