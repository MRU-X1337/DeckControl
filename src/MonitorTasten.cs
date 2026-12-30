using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

using DeckControl;

public static class MonitorSwitch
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
    const uint Invalid=0xffffffff, Validate=0x60, ApplyAndSave=0x2a0;
    static DisplaySettings Options {get{return StoreProfile.User.Display;}}
    static int Number(Route path) {
        return Array.IndexOf(Options.Targets,path.target.id);
    }
    static bool IsExpected(Route r, int n) {
        if(n<1 || n>Options.HdmiSlot || r.target.id!=Options.Targets[n] || r.target.technology!=(n==Options.HdmiSlot?5u:10u))return false;
        TargetName name=Info(r);
        string p=name.path??"";
        return name.tech==r.target.technology &&
            (p.StartsWith(@"\\?\DISPLAY#"+Options.Models[n]+"#",StringComparison.OrdinalIgnoreCase) ||
             (n==Options.HdmiSlot && p.StartsWith(@"\\?\DISPLAY#"+Options.AlternativeTV+"#",StringComparison.OrdinalIgnoreCase)));
    }
    static string SelectKey(Config all,int n) {
        if(n<1 || n>=Options.HdmiSlot)throw new ArgumentOutOfRangeException("n");
        string[] matches=all.routes.Where(r=>r.target.available!=0 && IsExpected(r,n))
            .Select(r=>r.Key).Distinct().ToArray();
        if(matches.Length!=1)
            throw new Exception("Bildschirm "+n+" wurde am erwarteten DisplayPort-Anschluss nicht erkannt. Bitte Kabel und Stromversorgung prüfen.");
        Route[] active=all.Active.ToArray();
        if(active.Any(r=>!IsExpected(r,Number(r))) || active.Select(r=>r.Desktop).Distinct().Count()!=active.Length ||
            active.Select(Number).Distinct().Count()!=active.Length)
            throw new Exception("Die Monitoranordnung hat sich geändert. Bitte die Anschlüsse und den erweiterten Desktop prüfen.");
        return matches[0];
    }
    static Config Current(Config all) {return Only(all,all.Active);}
    static bool AtOrigin(Config c,Route r) {
        Mode s=c.modes[r.source.index];
        return s.x==0 && s.y==0;
    }
    // Compact the display row around the configured or surviving primary.
    static Config Arrange(Config next,int previousPrimary) {
        Route[] ordered=next.routes.OrderBy(r=>Array.IndexOf(Options.Order,Number(r))).ToArray();
        int primary=ordered.Any(r=>Number(r)==Options.Primary)?Options.Primary:
            (previousPrimary>=1 && previousPrimary<Options.HdmiSlot && ordered.Any(r=>Number(r)==previousPrimary)
             ? previousPrimary : Number(ordered[0]));
        int x=0, origin=0;
        foreach(Route r in ordered) {
            if(Number(r)==primary)origin=x;
            Mode s=next.modes[r.source.index];
            if(s.type!=1 || s.width==0 || s.width>32768)throw new Exception("Ungültige Monitorgröße.");
            next.modes[r.source.index].x=x;
            next.modes[r.source.index].y=0;
            x+=checked((int)s.width);
        }
        foreach(Route r in ordered)next.modes[r.source.index].x-=origin;
        next.routes=next.routes.OrderByDescending(r=>Number(r)==primary).ToArray();
        return next;
    }
    static Config Build(Config all,Config current,int n,string key,int option) {
        Route formerMain=current.Active.Single(r=>AtOrigin(current,r));
        bool on=current.Active.Any(r=>r.Key==key);
        if(on && current.routes.Length<=1)
            throw new InvalidOperationException("Mindestens eine Anzeige muss aktiv bleiben. Bitte zuerst einen anderen Bildschirm einschalten.");
        Config next=Only(current,current.Active.Where(r=>r.Key!=key));
        if(!on) {
            var timing=Options.Timings[n];
            var used=new HashSet<string>(current.Active.Select(r=>r.Desktop));
            Route[] free=all.routes.Where(r=>r.Key==key && r.target.available!=0 && !used.Contains(r.Desktop))
                .OrderByDescending(r=>r.source.id==timing.SourceId).ToArray();
            if(free.Length==0)throw new Exception("Kein freier Anzeigepfad für Bildschirm "+n+" verfügbar.");
            Route add=free[0];
            add.flags=1; add.source.status=1; add.target.status=1;
            add.target.rotation=1; add.target.scaling=1; add.target.scan=1;
            add.target.hzNum=timing.RateNumerator; add.target.hzDen=timing.RateDenominator;
            var modes=new List<Mode>(next.modes);
            add.source.index=(uint)modes.Count;
            modes.Add(new Mode {type=1,adapter=add.source.adapter,id=add.source.id,width=timing.Width,height=timing.Height,format=4});
            add.target.index=Invalid;
            // Prefer the local timing. Let the driver supply an equivalent one if necessary.
            if(option==0) {
                add.target.index=(uint)modes.Count;
                modes.Add(new Mode {type=2,adapter=add.target.adapter,id=add.target.id,
                    a=timing.PixelClock,b=timing.HorizontalRate,c=timing.VerticalRate,
                    d=timing.ActiveSize,e=timing.RasterSize,f=255UL+(1UL<<32)});
            }
            next=new Config(next.routes.Concat(new[]{add}).ToArray(),modes.ToArray());
        }
        return Arrange(next,Number(formerMain));
    }
    static bool SameHz(uint num,uint den,uint otherNum,uint otherDen) {
        return den!=0 && otherDen!=0 && Math.Abs((double)num/den-(double)otherNum/otherDen)<0.05;
    }
    static bool GoodSignal(Config config,Route r,int n) {
        if(r.source.index>=config.modes.Length || r.target.index>=config.modes.Length)return false;
        Mode src=config.modes[r.source.index], dst=config.modes[r.target.index];
        var timing=Options.Timings[n];
        return src.type==1 && src.width==timing.Width && src.height==timing.Height && dst.type==2 &&
            dst.d==timing.ActiveSize && (dst.f>>32)==1 &&
            SameHz(r.target.hzNum,r.target.hzDen,timing.RateNumerator,timing.RateDenominator) &&
            SameHz((uint)dst.c,(uint)(dst.c>>32),timing.RateNumerator,timing.RateDenominator);
    }
    static bool Matches(Config wanted,Config actual) {
        if(wanted.routes.Length!=actual.routes.Length)return false;
        foreach(Route r in wanted.routes) {
            Route[] matches=actual.routes.Where(p=>p.Key==r.Key).ToArray();
            if(matches.Length!=1)return false;
            Route a=matches[0];
            if(a.source.index>=actual.modes.Length || a.target.index>=actual.modes.Length)return false;
            Mode s=wanted.modes[r.source.index], t=actual.modes[a.source.index];
            if(s.x!=t.x || s.y!=t.y || s.width!=t.width || s.height!=t.height ||
                r.target.rotation!=a.target.rotation ||
                !SameHz(r.target.hzNum,r.target.hzDen,a.target.hzNum,a.target.hzDen))return false;
            if(r.target.index!=Invalid) {
                Mode original=wanted.modes[r.target.index], now=actual.modes[a.target.index];
                if(original.d!=now.d || (original.f>>32)!=(now.f>>32) ||
                    !SameHz((uint)original.c,(uint)(original.c>>32),(uint)now.c,(uint)(now.c>>32)))return false;
            }
        }
        return true;
    }
    static string Summary(Config config) {
        return String.Join(" | ",config.Active.OrderBy(Number).Select(r=>{
            Mode s=config.modes[r.source.index];
            return String.Format("{0}{1}: {2}x{3} @ {4:F3} Hz, x={5}",Number(r),
                AtOrigin(config,r)?"*":"",s.width,s.height,(double)r.target.hzNum/r.target.hzDen,s.x);
        }));
    }
    public static string Status() {return Summary(Query(2));}
    public static string Preview(int n) {
        Config all=Query(1);string key=SelectKey(all,n);
        return Summary(Build(all,Current(all),n,key,0));
    }
    static void Switch(int n) {
        Config all=Query(1), current=Current(all);
        string key=SelectKey(all,n);
        bool turnOn=!current.Active.Any(r=>r.Key==key);
        Config next=null;
        int rc=-1;
        for(int i=0;i<(turnOn?2:1);i++) {
            next=Build(all,current,n,key,i);
            rc=next.Set(Validate);
            if(rc==0 || rc==5)break;
        }
        Check(rc,"Konfiguration für Bildschirm "+n+" prüfen");
        if(!Matches(current,Query(2)))throw new Exception("Die Anzeigeanordnung wurde gerade geändert. Bitte erneut versuchen.");
        Check(next.Set(ApplyAndSave),"Bildschirm "+n+" umschalten");
        for(int attempt=0;attempt<12;attempt++) {
            Thread.Sleep(250);
            Config actual;
            // Bei einem Signalwechsel kann der Treiber kurz noch keine Modi liefern.
            try {actual=Query(2);}
            catch(Exception) {continue;}
            if(Matches(next,actual) && (!turnOn || GoodSignal(actual,actual.Active.Single(r=>r.Key==key),n)))return;
        }
        if(current.Set(Validate)==0 && current.Set(ApplyAndSave)==0)
            throw new Exception("Das angeforderte Bildsignal konnte nicht bestätigt werden. Die vorherige Anordnung wurde wiederhergestellt.");
        throw new Exception("Bitte die Anzeigeanordnung in den Windows-Einstellungen prüfen.");
    }
    public static void Toggle(int n) {
        if(!StoreProfile.Personal || Options==null)return;
        bool acquired;
        string problem=null;
        using(var mutex=new Mutex(true,@"Local\DeckControl.DisplaySwitch",out acquired)) {
            if(!acquired)return;
            try {Options.Validate(); Switch(n);}
            catch(Exception e) {problem=e.Message;}
            finally {mutex.ReleaseMutex();}
        }
        if(problem!=null)
            MessageBox.Show(problem,"DeckControl · Bildschirm "+n,MessageBoxButtons.OK,MessageBoxIcon.Information,MessageBoxDefaultButton.Button1,MessageBoxOptions.DefaultDesktopOnly);
    }
}
