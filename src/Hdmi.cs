using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

using DeckControl;

public static class TvSwitch
{
    [StructLayout(LayoutKind.Sequential)] struct Adapter {
        public uint low, high;
        public override string ToString() {return high.ToString("X8")+low.ToString("X8");}
    }
    [StructLayout(LayoutKind.Sequential)] struct Source {
        public Adapter adapter;
        public uint id, index, status;
    }
    [StructLayout(LayoutKind.Sequential)] struct Target {
        public Adapter adapter;
        public uint id, index, technology, rotation, scaling, hzNum, hzDen, scan, available, status;
    }
    [StructLayout(LayoutKind.Sequential)] struct Route {
        public Source source;
        public Target target;
        public uint flags;
        public bool Active {get {return (flags&1)!=0;}}
        public string Key {get {return target.adapter+"/"+target.id;}}
        public string Desktop {get {return source.adapter+"/"+source.id;}}
    }
    [StructLayout(LayoutKind.Explicit, Size=64)] struct Mode {
        [FieldOffset(0)] public uint type;
        [FieldOffset(4)] public uint id;
        [FieldOffset(8)] public Adapter adapter;
        [FieldOffset(16)] public uint width;
        [FieldOffset(20)] public uint height;
        [FieldOffset(24)] public uint format;
        [FieldOffset(28)] public int x;
        [FieldOffset(32)] public int y;
        // The entire 48-byte union must survive copies, including video timings.
        [FieldOffset(16)] public ulong a;
        [FieldOffset(24)] public ulong b;
        [FieldOffset(32)] public ulong c;
        [FieldOffset(40)] public ulong d;
        [FieldOffset(48)] public ulong e;
        [FieldOffset(56)] public ulong f;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct TargetName {
        public uint type,size;
        public Adapter adapter;
        public uint id, flags, tech;
        public ushort manufacturer,product;
        public uint connector;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string friendly;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string path;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct SourceName {
        public uint type, size;
        public Adapter adapter;
        public uint id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string name;
    }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint nr, out uint nm);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags,ref uint nr,[Out] Route[] routes,ref uint nm,[Out] Mode[] modes,IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TargetName d);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName d);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint nr,[In] Route[] routes,uint nm,[In] Mode[] modes,uint flags);
    static void Check(int rc, string task) { if(rc!=0) throw new Exception(task+" ("+rc+"): "+new Win32Exception(rc).Message); }
    class Config {
        public Route[] routes;
        public Mode[] modes;
        public Config(Route[] r, Mode[] m) { routes=r;modes=m; }
        public int Set(uint flags) {return SetDisplayConfig((uint)routes.Length,routes,(uint)modes.Length,modes,flags);}
        public IEnumerable<Route> Active {get {return routes.Where(r=>r.Active);}}
    }
    static Config Query(uint flags) {
        for(int i=0;i<5;i++){
            uint nr,nm;
            Check(GetDisplayConfigBufferSizes(flags,out nr,out nm),"Bildschirme ermitteln");
            Route[] r=new Route[nr]; Mode[] m=new Mode[nm];
            int rc=QueryDisplayConfig(flags,ref nr,r,ref nm,m,IntPtr.Zero);
            if(rc==122)continue;
            Check(rc,"Anzeigen abfragen");
            Array.Resize(ref r,(int)nr); Array.Resize(ref m,(int)nm);
            return new Config(r,m);
        }
        throw new Exception("Die Anzeigen werden gerade neu erkannt. Bitte erneut versuchen.");
    }
    static TargetName Info(Route r) {
        TargetName n=new TargetName {type=2,size=(uint)Marshal.SizeOf(typeof(TargetName)),adapter=r.target.adapter,id=r.target.id};
        int rc=DisplayConfigGetDeviceInfo(ref n);
        if(rc!=0 && r.Active) Check(rc,"Anzeigenamen lesen");
        return n;
    }
    static string SourceDisplay(Route r) {
        SourceName n=new SourceName {type=1,size=(uint)Marshal.SizeOf(typeof(SourceName)),adapter=r.source.adapter,id=r.source.id};
        return DisplayConfigGetDeviceInfo(ref n)==0?n.name:"?";
    }
    const uint HDMI=5, Invalid=0xffffffff, Validate=0x60, ApplyAndSave=0x2a0;
    static DisplaySettings Options {get{return StoreProfile.User.Display;}}
    static DisplayTiming Timing {get{return Options.Timings[Options.HdmiSlot];}}
    static bool IsTv(Route r) {
        if(r.target.technology!=HDMI || r.target.id!=Options.Targets[Options.HdmiSlot] || r.target.available==0) return false;
        TargetName n=Info(r);
        string p=n.path??"";
        return n.tech==HDMI && Options.HdmiConnectors.Contains(n.connector)
            && (p.StartsWith(@"\\?\DISPLAY#"+Options.Models[Options.HdmiSlot]+"#",StringComparison.OrdinalIgnoreCase)
             || p.StartsWith(@"\\?\DISPLAY#"+Options.AlternativeTV+"#",StringComparison.OrdinalIgnoreCase));
    }
    static string TvKey(Config all) {
        string[] ids=all.routes.Where(IsTv).Select(r=>r.Key).Distinct().ToArray();
        if(ids.Length!=1) throw new Exception("Fernseher am HDMI-Anschluss nicht eindeutig erkannt. Bitte Fernseher und HDMI-Kabel prüfen.");
        return ids[0];
    }
    // Remap mode indexes, preserving shared sources and all monitor timings.
    static uint CopyMode(uint index, Mode[] original, Dictionary<uint,uint> map, List<Mode> result) {
        if(index==Invalid)return Invalid;
        if(!map.ContainsKey(index)){
            map.Add(index,(uint)result.Count);
            result.Add(original[index]);
        }
        return map[index];
    }
    static Config Only(Config all, IEnumerable<Route> selected) {
        var modes=new List<Mode>(); var paths=new List<Route>();
        var map=new Dictionary<uint,uint>();
        foreach(Route original in selected) {
            Route r=original;
            r.source.index=CopyMode(r.source.index,all.modes,map,modes);
            r.target.index=CopyMode(r.target.index,all.modes,map,modes);
            paths.Add(r);
        }
        return new Config(paths.ToArray(),modes.ToArray());
    }
    static Config WithoutTv(Config active, string key) {
        Config next=Only(active,active.Active.Where(r=>r.Key!=key));
        if(next.routes.Length==0)throw new Exception("Der Fernseher ist die einzige aktive Anzeige. Er bleibt verbunden.");
        if(!next.routes.Any(r=>next.modes[r.source.index].x==0 && next.modes[r.source.index].y==0))
            throw new Exception("Der Fernseher ist die Hauptanzeige. Bitte zuerst einen anderen Hauptbildschirm festlegen.");
        return next;
    }
    static Config WithTv(Config active, Config all, string key, int option) {
        var used=new HashSet<string>(active.Active.Select(r=>r.Desktop));
        Route[] free=all.routes.Where(r=>r.Key==key && r.target.available!=0 && !used.Contains(r.Desktop))
            .OrderByDescending(r=>r.source.id==Timing.SourceId).ToArray();
        if(free.Length==0)throw new Exception("Für den Fernseher ist kein freier Anzeigeausgang verfügbar.");
        Route tv=free[0];
        tv.flags=1; tv.source.status=1; tv.target.status=1;
        tv.target.rotation=1; tv.target.scaling=1;
        tv.target.hzNum=Timing.RateNumerator;tv.target.hzDen=Timing.RateDenominator;tv.target.scan=1;
        tv.source.index=Invalid; tv.target.index=Invalid;
        var modes=new List<Mode>(active.modes);
        // Extend the current desktop on the configured side, keeping other paths fixed.
        var screens=active.Active.Select(r=>active.modes[r.source.index]);
        Mode edge=Options.HdmiLeft?screens.OrderBy(m=>m.x).First():
            screens.OrderByDescending(m=>checked(m.x+(int)m.width)).First();
        int left=checked(Options.HdmiLeft?edge.x-(int)Timing.Width:edge.x+(int)edge.width);
        Mode source=new Mode {type=1,adapter=tv.source.adapter,id=tv.source.id,width=Timing.Width,height=Timing.Height,
            format=4,x=left,y=edge.y};
        tv.source.index=(uint)modes.Count;
        modes.Add(source);
        if(option==0) {
            Mode target=new Mode {type=2,adapter=tv.target.adapter,id=tv.target.id,
                a=Timing.PixelClock,b=Timing.HorizontalRate,c=Timing.VerticalRate,
                d=Timing.ActiveSize,e=Timing.RasterSize,f=255UL+(1UL<<32)};
            tv.target.index=(uint)modes.Count;
            modes.Add(target);
        }
        return new Config(active.routes.Concat(new[]{tv}).ToArray(),modes.ToArray());
    }
    static string Summary(Config config) {
        return String.Join(" | ",config.Active.Select(r=>{
            if(r.source.index==Invalid)return r.Key+" auto";
            Mode s=config.modes[r.source.index];
            return String.Format("{0} {1} {2}x{3} ({4},{5}) {6}/{7}Hz",SourceDisplay(r),Info(r).friendly,s.width,s.height,s.x,s.y,r.target.hzNum,r.target.hzDen);
        }));
    }
    static bool SameOthers(Config before,Config after,string key) {
        Route[] a=before.Active.Where(r=>r.Key!=key).ToArray();
        Route[] b=after.Active.Where(r=>r.Key!=key).ToArray();
        if(a.Length!=b.Length)return false;
        foreach(Route r in a) {
            Route[] matches=b.Where(item=>item.Key==r.Key).ToArray();
            if(matches.Length!=1)return false;
            Route check=matches[0];
            Mode s=before.modes[r.source.index], t=after.modes[check.source.index];
            if(s.x!=t.x || s.y!=t.y || s.width!=t.width || s.height!=t.height || r.target.rotation!=check.target.rotation ||
                (ulong)r.target.hzNum*check.target.hzDen!=(ulong)check.target.hzNum*r.target.hzDen) return false;
        }
        return true;
    }
    static bool IsExpectedSignal(Config config, string key) {
        Route[] tv=config.Active.Where(r=>r.Key==key).ToArray();
        if(tv.Length!=1)return false;
        Route path=tv[0];
        if(path.source.index>=config.modes.Length || path.target.index>=config.modes.Length)return false;
        Mode desktop=config.modes[path.source.index], signal=config.modes[path.target.index];
        return desktop.type==1 && desktop.width==Timing.Width && desktop.height==Timing.Height
            && path.target.hzDen!=0 && (ulong)path.target.hzNum*Timing.RateDenominator==(ulong)Timing.RateNumerator*path.target.hzDen
            && signal.type==2 && signal.d==Timing.ActiveSize
            && (signal.c>>32)!=0 && (ulong)(uint)signal.c*Timing.RateDenominator==Timing.RateNumerator*(signal.c>>32)
            && (signal.f>>32)==1;
    }
    public static string TvStatus() {
        Config all=Query(1); string key=TvKey(all);
        if(!all.Active.Any(r=>r.Key==key))return "HDMI getrennt";
        Route tv=all.Active.Single(r=>r.Key==key);
        Mode s=all.modes[tv.source.index], t=all.modes[tv.target.index];
        return String.Format("Desktop {0}x{1}, HDMI {2}x{3}, {4}/{5} Hz, Signal korrekt={6}",
            s.width,s.height,(uint)t.d,t.d>>32,(uint)t.c,t.c>>32,IsExpectedSignal(all,key));
    }
    static Config Current(Config all) {return Only(all,all.Active);}
    public static string Status() {return Summary(Query(2));}
    public static string Plan() {
        Config all=Query(1), current=Current(all); string key=TvKey(all);
        Config next=current.Active.Any(r=>r.Key==key)?WithoutTv(current,key):WithTv(current,all,key,0);
        return Summary(next);
    }
    public static string TestPlan() {
        Config all=Query(1), current=Current(all); string key=TvKey(all);
        Config off=WithoutTv(current,key), on=WithTv(off,all,key,0);
        if(!SameOthers(current,off,key) || !SameOthers(current,on,key) ||
            off.Active.Any(r=>r.Key==key) || on.Active.Count(r=>r.Key==key)!=1)
            throw new Exception("Unerwartete Änderung an einer Anzeige.");
        Timing.Validate();
        if(!IsExpectedSignal(on,key))
            throw new Exception("Die geplante HDMI-Ausgabe weicht vom Profil ab.");
        return "AUS "+Summary(off)+Environment.NewLine+"EIN "+Summary(on);
    }
    static void Switch() {
        Config all=Query(1), current=Current(all); string key=TvKey(all);
        bool turnOn=!current.Active.Any(r=>r.Key==key);
        Config next=null;
        int rc=-1;
        // Nur das Timing darf der Treiber alternativ bestimmen. Auflösung und Hz bleiben vorgegeben.
        for(int i=0;i<(turnOn?2:1);i++) {
            next=turnOn?WithTv(current,all,key,i):WithoutTv(current,key);
            if(!SameOthers(current,next,key))throw new Exception("Die Monitoranordnung hat sich geändert. Bitte erneut versuchen.");
            rc=next.Set(Validate);
            if(rc==0 || rc==5)break;
        }
        Check(rc,"Anzeigeeinstellungen prüfen");
        Config fresh=Query(2);
        if(!SameOthers(current,fresh,key) || fresh.Active.Any(r=>r.Key==key)==turnOn)
            throw new Exception("Die Anzeigeanordnung wurde zwischenzeitlich geändert. Bitte erneut versuchen.");
        Check(next.Set(ApplyAndSave),"Fernseher umschalten");
        for(int attempt=0;attempt<8;attempt++) {
            Thread.Sleep(250);
            Config actual;
            try{actual=Query(2);}catch(Exception){continue;}
            bool correct=turnOn?IsExpectedSignal(actual,key):!actual.Active.Any(r=>r.Key==key);
            if(correct && SameOthers(current,actual,key))return;
        }
        if(current.Set(Validate)==0 && current.Set(ApplyAndSave)==0)
            throw new Exception("Windows konnte die gewünschte Anzeigeeinstellung nicht bestätigen. Die vorherige Einstellung wurde wiederhergestellt.");
        throw new Exception("Bitte die Anzeigeanordnung in den Windows-Einstellungen prüfen.");
    }
    public static void Toggle() {
        if(!StoreProfile.Personal || Options==null)return;
        bool acquired;
        using(var mutex=new Mutex(true,@"Local\DeckControl.DisplaySwitch",out acquired)) {
            if(!acquired)return;
            try {Options.Validate(); Switch();}
            catch(Exception e) {MessageBox.Show(e.Message,"DeckControl · HDMI",MessageBoxButtons.OK,MessageBoxIcon.Information,MessageBoxDefaultButton.Button1,MessageBoxOptions.DefaultDesktopOnly);}
            finally {mutex.ReleaseMutex();}
        }
    }
}
