using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeckControl {
// Windows 10/11 x64. Manifest provider Microsoft-Windows-DXGI, not a
// kernel logger. Only Present and PresentMultiplaneOverlay starts (v0).
// The value is a rate of submitted frames, not a monitor refresh rate.
// No command line, screen contents or other provider data are retained.
internal sealed class NativeFrames : IDisposable {
    const string Name = "DeckControl.ForegroundFrames.v1";
    internal static readonly Guid Dxgi = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    const ushort Present = 42, Overlay = 55;
    const uint RealTime = 0x100, NoPerCpu = 0x10000000;
    const uint RawQpc = 0x1000, UseEventRecord = 0x10000000;
    const uint PidFilter = 0x80000004, EventFilter = 0x80000200;
    const int MaxPid = 8; // MAX_EVENT_FILTER_PID_COUNT (evntprov.h)
    // Layouts from Windows SDK evntrace.h, evntcons.h, evntprov.h.
    // EVENT_TRACE_PROPERTIES is 120 bytes, plus a writable logger name.
    [StructLayout(LayoutKind.Explicit, Size=120+2048)]
    struct Properties {
        [FieldOffset(0)] public uint allocation;
        [FieldOffset(40)] public uint clock;
        [FieldOffset(44)] public uint flags;
        [FieldOffset(48)] public uint bufferKB;
        [FieldOffset(52)] public uint minimum;
        [FieldOffset(56)] public uint maximum;
        [FieldOffset(64)] public uint mode;
        [FieldOffset(68)] public uint flushSeconds;
        [FieldOffset(116)] public uint nameOffset;
    }
    [StructLayout(LayoutKind.Explicit, Size=448)]
    struct Log {
        [FieldOffset(8)] public IntPtr logger;
        [FieldOffset(28)] public uint mode;
        [FieldOffset(424)] public IntPtr callback;
    }
    [StructLayout(LayoutKind.Explicit, Size=112)]
    internal struct Record {
        [FieldOffset(4)] public ushort flags;
        [FieldOffset(12)] public uint pid;
        [FieldOffset(16)] public long timestamp;
        [FieldOffset(24)] public Guid provider;
        [FieldOffset(40)] public ushort id;
        [FieldOffset(42)] public byte version;
        [FieldOffset(86)] public ushort length;
        [FieldOffset(96)] public IntPtr data;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Enable {
        public uint version, flags, controls;
        public Guid source;
        public IntPtr filters;
        public uint count;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void Callback([In] ref Record record);
    [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint StartTraceW(out ulong id,string name,ref Properties p);
    [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint ControlTraceW(ulong id,string name,ref Properties p,uint command);
    [DllImport("advapi32.dll",ExactSpelling=true)]
    static extern uint EnableTraceEx2(ulong id,ref Guid provider,uint command,byte level,
        ulong any,ulong all,uint timeout,ref Enable settings);
    [DllImport("advapi32.dll",ExactSpelling=true)]
    static extern ulong OpenTraceW(ref Log log);
    [DllImport("advapi32.dll",ExactSpelling=true)]
    static extern uint ProcessTrace([In] ref ulong consumer,uint count,IntPtr start,IntPtr end);
    [DllImport("advapi32.dll",ExactSpelling=true)]
    static extern uint CloseTrace(ulong consumer);

    readonly PresentSeries series;
    readonly object gate=new object();
    readonly Callback callback;
    readonly uint[] pids=new uint[MaxPid];
    ulong session,consumer=ulong.MaxValue;
    Thread thread;
    HashSet<uint> previous;
    uint previousTarget;
    volatile bool stopped,enabled;
    internal bool Enabled {get{return enabled && !stopped;}}
    internal NativeFrames(PresentSeries samples){series=samples;callback=OnEvent;}

    internal static int Select(HashSet<uint> owners,uint primary,uint[] output){
        int n=0;
        if(primary!=0 && owners.Contains(primary))output[n++]=primary;
        foreach(uint owner in owners) {
            if(n>=MaxPid)break;
            if(owner!=0 && owner!=primary)output[n++]=owner;
        }
        return n;
    }
    // Require a known architecture and enough bytes for the pointer,
    // flags and sync interval. Treat the swap chain as an opaque integer.
    internal static void Accept(PresentSeries samples,ref Record r,long now) {
        if(r.provider!=Dxgi || (r.id!=Present && r.id!=Overlay) || r.version!=0 ||
            r.pid==0 || r.data==IntPtr.Zero)return;
        int arch=r.flags & 0x60;
        if(arch!=0x20 && arch!=0x40)return;
        int width=arch==0x20?4:8;
        if(r.length<width+8 || (Marshal.ReadInt32(r.data,width)&1)!=0)return; // DXGI_PRESENT_TEST
        ulong swap=width==4?unchecked((uint)Marshal.ReadInt32(r.data)):unchecked((ulong)Marshal.ReadInt64(r.data));
        samples.Present(r.pid,swap,r.timestamp,now);
    }
    void OnEvent(ref Record r){
        if(!Enabled)return;
        try { Accept(series,ref r,Stopwatch.GetTimestamp()); } catch(Exception) { }
    }
    static Properties Settings(){
        return new Properties{allocation=120+2048,clock=1,flags=0x20000,bufferKB=4,minimum=2,
                              maximum=8,mode=RealTime|NoPerCpu,flushSeconds=1,nameOffset=120};
    }
    bool Open(){
        if(IntPtr.Size!=8)return false;
        Properties p=Settings();
        ulong owned;
        // Never attach to, replace, stop or repair a session owned by another instance.
        if(StartTraceW(out owned,Name,ref p)!=0)return false;
        session=owned;
        AppDomain.CurrentDomain.ProcessExit+=Exit;
        IntPtr name=Marshal.StringToHGlobalUni(Name);
        var log=new Log{logger=name,mode=RealTime|RawQpc|UseEventRecord,
                        callback=Marshal.GetFunctionPointerForDelegate(callback)};
        try {consumer=OpenTraceW(ref log);}
        finally {Marshal.FreeHGlobal(name); }
        if(consumer==ulong.MaxValue)return false;
        ulong reader=consumer;
        thread=new Thread(delegate(){
            try {ProcessTrace(ref reader,1,IntPtr.Zero,IntPtr.Zero);}
            catch(Exception) { }
            finally {
                lock(gate){Stop();}
                GC.KeepAlive(callback);
            }
        }){IsBackground=true,Name="DeckControl DXGI"};
        thread.Start();
        return true;
    }
    // Two EVENT_FILTER_DESCRIPTORs followed by the PID list and
    // EVENT_FILTER_EVENT_ID. Filtering is mandatory, including on failure.
    internal static void BuildFilters(IntPtr data,uint[] ids,int count){
        if(count<1 || count>MaxPid)throw new ArgumentOutOfRangeException("count");
        Marshal.WriteIntPtr(data,0,IntPtr.Add(data,32));
        Marshal.WriteInt32(data,8,4*count);
        Marshal.WriteInt32(data,12,unchecked((int)PidFilter));
        Marshal.WriteIntPtr(data,16,IntPtr.Add(data,64));
        Marshal.WriteInt32(data,24,8);
        Marshal.WriteInt32(data,28,unchecked((int)EventFilter));
        for(int i=0;i<count;i++)Marshal.WriteInt32(data,32+4*i,unchecked((int)ids[i]));
        Marshal.WriteInt16(data,64,1); // FilterIn = TRUE, Reserved = 0
        Marshal.WriteInt16(data,66,2);
        Marshal.WriteInt16(data,68,(short)Present);
        Marshal.WriteInt16(data,70,(short)Overlay);
    }
    bool Configure(int count){
        var provider=Dxgi;
        var cfg=new Enable{version=2};
        if(count==0)return EnableTraceEx2(session,ref provider,0,0,0,0,0,ref cfg)==0;
        var data=Marshal.AllocHGlobal(72);
        try {
            BuildFilters(data,pids,count);
            cfg.filters=data;cfg.count=2;
            return EnableTraceEx2(session,ref provider,1,5,2,0,0,ref cfg)==0;
        } finally {Marshal.FreeHGlobal(data);}
    }
    internal void Targets(HashSet<uint> owners,uint primary){
        lock(gate){
            if(stopped || (previousTarget==primary && previous!=null && previous.SetEquals(owners)))return;
            try {
                int count=Select(owners,primary,pids);
                if(session==0 && count==0)return;
                if((session==0 && !Open()) || !Configure(count)){Stop();return;}
                previous=owners;previousTarget=primary;enabled=count!=0;
            } catch(Exception){Stop();}
        }
    }
    void Exit(object sender,EventArgs args){Dispose();}
    void Stop(){
        if(stopped)return;
        stopped=true;enabled=false;
        AppDomain.CurrentDomain.ProcessExit-=Exit;
        if(session!=0){
            try {var p=Settings();ControlTraceW(session,null,ref p,1);}catch(Exception){}
            session=0;
        }
        if(consumer!=ulong.MaxValue){
            try {CloseTrace(consumer);}catch(Exception){}
            consumer=ulong.MaxValue;
        }
    }
    public void Dispose(){
        lock(gate){Stop();}
        if(thread!=null && thread.IsAlive && thread!=Thread.CurrentThread)thread.Join(500);
        GC.KeepAlive(callback);
    }
}
}
