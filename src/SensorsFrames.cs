using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

using System.Text;

namespace DeckControl {
// In-process DXGI events, then display-driver counters. The separately
// installed PresentMon is used only with an explicit compatibility opt-in.
internal sealed class FrameMeter : IDisposable
{
    // Intel PresentMon is a separate tool. Only accept the pinned x64 release
    // selected in the user profile. The file is never supplied by the Store package.
    const string ExpectedHash = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a";
    const string ToolFile = "PresentMon-2.6.1-x64.exe";
    static string Tool {get{return StoreProfile.PresentMon;}}
    internal static bool Verified(Stream file) {
        using (var sha = System.Security.Cryptography.SHA256.Create()) {
            return String.Equals(BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""),
                ExpectedHash, StringComparison.OrdinalIgnoreCase);
        }
    }
    // Hold the read handle from verification until the private ETW session is
    // stopped, denying file writes/replacements in between.
    FileStream verifiedTool;
    readonly string session = "DeckControl-" + Guid.NewGuid().ToString("N");
    SensorJob job;
    NativeFrames native;
    readonly PresentSeries series = new PresentSeries(false);
    readonly FrameDisplay hold = new FrameDisplay();
    HashSet<uint> eligible = new HashSet<uint>();
    static readonly long Hz = Stopwatch.Frequency;
    static readonly long FrameWindow = Hz / 2;

    Process monitor;
    bool closed, launched;
    string name = "", executable = "";
    // The active profile already retains the PNG. Never keep a neutral preview across import.
    internal static byte[] Fallback { get {
        try { return StoreProfile.Graphic("sensors/gamepad.png"); } catch { return null; }
    } }
    uint target;
    IntPtr focus;
    long lastTree;
    bool browser;
    string lastLabel;
    byte[] lastIcon;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry {
        public uint size, usage, pid; public UIntPtr heap;
        public uint module, threads, parent; public int priority; public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string exe;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32First(IntPtr h, ref Entry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32Next(IntPtr h, ref Entry e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint rights, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);

    static string GetName(uint pid, out string executable) {
        executable = "";
        if (pid == 0) return "";
        IntPtr handle = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle != IntPtr.Zero) {
            try {
                int length = 1024;
                StringBuilder file = new StringBuilder(length);
                if (QueryFullProcessImageName(handle, 0, file, ref length)) {
                    executable = file.ToString();
                    return Path.GetFileNameWithoutExtension(executable);
                }
            } finally { CloseHandle(handle); }
        }
        try {
            using (Process p = Process.GetProcessById((int)pid))
                return p.ProcessName.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ');
        } catch { }
        // Some protected applications do not expose an image path. Read
        // only the executable name of the foreground PID from the OS list.
        IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot != new IntPtr(-1)) {
            try {
                Entry item = new Entry { size = (uint)Marshal.SizeOf(typeof(Entry)) };
                if (Process32First(snapshot, ref item)) do {
                    if (item.pid == pid) return Path.GetFileNameWithoutExtension(item.exe ?? "");
                } while (Process32Next(snapshot, ref item));
            } finally { CloseHandle(snapshot); }
        }
        return "";
    }

    // A bootstrapping window can retain focus while a child presents.
    // Follow only known Fortnite descendants, never a global name match.
    static bool IsFortnite(string app) {
        return app.StartsWith("fortnite", StringComparison.OrdinalIgnoreCase)
            && AudioWindow.Recognize(app, "") == "fortnite";
    }
    static bool IsClient(string app) {
        return app == "fortniteclient-win64-shipping" || app == "fortniteclient" || app == "fortnite";
    }
    static bool IsWhatsApp(string app) {
        return app=="whatsapp.root" || app=="whatsapp" || app=="whatsappdesktop" || app=="whatsapp.beta";
    }
    static bool RenderCandidate(string app,string exe,bool fortnite,bool whatsapp) {
        return exe==app || (fortnite && IsFortnite(exe)) || (whatsapp && IsWhatsApp(exe)) ||
            ((whatsapp || app=="ms-teams" || app=="teams") && exe=="msedgewebview2");
    }
    // A cold WhatsApp launch can create its renderer after the window.
    // Retry twice until the first reading, then use the normal refresh period.
    long ownerStart;
    int ownerRetry;
    void BeginOwners(string app,long now) {
        ownerStart=now;
        ownerRetry=IsWhatsApp(app.ToLowerInvariant()) ? 2 : 0;
    }
    bool RetryOwners(long now) {
        if (ownerRetry==0 || now-ownerStart<(ownerRetry==2?3:9)*Hz/10) return false;
        ownerRetry--;
        return true;
    }
    static HashSet<uint> FindOwners(uint pid, string processName) {
        HashSet<uint> owners = new HashSet<uint>();
        if (pid == 0) return owners;
        owners.Add(pid);
        string app = processName.ToLowerInvariant();
        bool fortnite = IsFortnite(app);
        bool whatsapp=IsWhatsApp(app);
        if (!fortnite && !whatsapp) switch (app) {
            case "chrome": case "msedge": case "brave": case "firefox": case "opera":
            case "ms-teams": case "teams": case "discord": case "codex": case "chatgpt":
            case "spotify": case "vivaldi": case "code": break;
            default: return owners;
        }
        IntPtr h = CreateToolhelp32Snapshot(2, 0);
        if (h == new IntPtr(-1)) return owners;
        List<Entry> children = new List<Entry>();
        try {
            Entry item = new Entry { size = (uint)Marshal.SizeOf(typeof(Entry)) };
            if (Process32First(h, ref item)) do {
                string exe = Path.GetFileNameWithoutExtension(item.exe ?? "").ToLowerInvariant();
                if (RenderCandidate(app,exe,fortnite,whatsapp))
                    children.Add(item);
            } while (Process32Next(h, ref item));
        } finally { CloseHandle(h); }
        return RelatedOwners(owners, children, fortnite);
    }
    static HashSet<uint> RelatedOwners(HashSet<uint> owners, List<Entry> children, bool fortnite) {
        for (int i = 0; i < 6; i++) {
            int before = owners.Count;
            foreach (Entry child in children)
                if (owners.Contains(child.parent)) owners.Add(child.pid);
            if (before == owners.Count) break;
        }
        if (fortnite && owners.Count > 1) {
            var clients = new HashSet<uint>();
            foreach (Entry child in children)
                if (owners.Contains(child.pid) && IsClient(Path.GetFileNameWithoutExtension(child.exe ?? "").ToLowerInvariant()))
                    clients.Add(child.pid);
            if (clients.Count != 0) return clients;
        }
        return owners;
    }

    static ProcessStartInfo Command(string args) {
        return new ProcessStartInfo {
            FileName = Tool, WorkingDirectory = Path.GetDirectoryName(Tool),
            Arguments = args, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
    }


    // On x64 Windows the display driver's per-process Blt/Flip counter can
    // provide a second, approximate rate when PresentMon is unavailable.
    // Never use queued frames, desktop-wide counts or monitor refresh rates.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo {
        public int size, left, top, right, bottom, wl, wt, wr, wb, flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Display {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string device;
        public uint handle, low, high, source;
    }
    // Windows SDK d3dkmthk.h, D3DKMT_QUERYSTATISTICS_PROCESS_VIDPNSOURCE.
    [StructLayout(LayoutKind.Explicit, Size=0x1000)]
    struct Stats {
        [FieldOffset(0)] public uint type;
        [FieldOffset(4)] public uint low;
        [FieldOffset(8)] public uint high;
        [FieldOffset(16)] public IntPtr process;
        [FieldOffset(24)] public uint frame;
        [FieldOffset(800)] public uint source;
    }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo info);
    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromGdiDisplayName(ref Display d);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryStatistics(ref Stats query);
    Display display;
    IntPtr lastDisplay;
    long lastCheck;
    sealed class Sample {
        public long stamp;
        public Dictionary<uint,uint> frames = new Dictionary<uint,uint>();
    }
    readonly Queue<Sample> samples = new Queue<Sample>(5);
    Sample spare;
    // Keep at most one handle per candidate for the two-second ownership cache.
    // An inaccessible process is not probed every 125 ms.
    readonly Dictionary<uint,IntPtr> handles = new Dictionary<uint,IntPtr>();
    void ClearHandles() {
        foreach (var h in handles.Values) if (h != IntPtr.Zero) CloseHandle(h);
        handles.Clear();
    }
    bool Count(IntPtr h, out uint value) {
        Stats stats = new Stats {type=8, low=display.low, high=display.high, source=display.source, process=h};
        bool ok = D3DKMTQueryStatistics(ref stats)==0;
        value = stats.frame;
        return ok;
    }
    bool ReadCount(uint pid, out uint value) {
        value = 0;
        IntPtr cached;
        if (handles.TryGetValue(pid, out cached)) return cached != IntPtr.Zero && Count(cached, out value);
        for (int i=0; i<2; ++i) {
            IntPtr h=OpenProcess(i==0 ? 0x1000U : 0x400U,false,pid);
            if(h==IntPtr.Zero) continue;
            try {
                if(Count(h,out value)) {
                    handles.Add(pid,h);
                    h=IntPtr.Zero;
                    return true;
                }
            } finally { if(h!=IntPtr.Zero) CloseHandle(h); }
        }
        handles.Add(pid,IntPtr.Zero);
        return false;
    }

    double DriverRate(long now) {
        if(focus==IntPtr.Zero || IntPtr.Size!=8 || eligible.Count==0) return double.NaN;
        IntPtr mon=MonitorFromWindow(focus,2);
        if(mon==IntPtr.Zero) return double.NaN;
        if(mon!=lastDisplay || now-lastCheck>10*Hz) {
            MonitorInfo m=new MonitorInfo {size=Marshal.SizeOf(typeof(MonitorInfo))};
            if(!GetMonitorInfo(mon,ref m)) return double.NaN;
            Display d=new Display {device=m.device};
            if(D3DKMTOpenAdapterFromGdiDisplayName(ref d)!=0) return double.NaN;
            D3DKMTCloseAdapter(ref d.handle);
            if(d.low!=display.low || d.high!=display.high || d.source!=display.source || mon!=lastDisplay) {
                ClearHandles();
                samples.Clear();
            }
            display=d; lastDisplay=mon; lastCheck=now;
        }
        Sample current=spare ?? new Sample();
        spare=null;
        current.frames.Clear();
        current.stamp=Stopwatch.GetTimestamp();
        int n=0;
        foreach(uint id in eligible) {
            if(n++==32) break;
            uint value;
            if(ReadCount(id,out value)) current.frames.Add(id,value);
        }
        if(current.frames.Count==0 || GetForegroundWindow()!=focus) { spare=current; samples.Clear(); return double.NaN; }
        while(samples.Count>0 && current.stamp-samples.Peek().stamp>FrameWindow+Hz/10)
            spare=samples.Dequeue();
        int best=0;
        if(samples.Count>0) {
            Sample old=samples.Peek();
            double seconds=(current.stamp-old.stamp)/(double)Hz;
            if(seconds>=0.08) foreach(var kv in current.frames) {
                uint before;
                if(!old.frames.TryGetValue(kv.Key,out before) || kv.Value<=before) continue;
                double fps=(kv.Value-before)/seconds;
                if(fps>=0.5 && fps<10000) best=Math.Max(best,(int)Math.Round(fps));
            }
        }
        samples.Enqueue(current);
        while(samples.Count>4) spare=samples.Dequeue();
        return best>0 ? best : double.NaN;
    }

    void Start() {
        launched = true;
        if (!StoreProfile.ExternalHelpers) return;
        try {
            if (String.IsNullOrEmpty(Tool))return;
            verifiedTool = File.Open(Tool, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Verified(verifiedTool)) { CloseMonitor(); return; }
            job = new SensorJob();
            monitor = new Process();
            monitor.StartInfo = Command("--session_name " + session +
                " --output_stdout --v1_metrics --qpc_time --no_console_stats" +
                " --no_track_input --no_track_gpu --no_track_display");
            monitor.OutputDataReceived += OnLine;
            if (!monitor.Start() || !job.Track(monitor)) { CloseMonitor(); return; }
            monitor.BeginErrorReadLine();
            monitor.BeginOutputReadLine();
        } catch { CloseMonitor(); }
    }

    void OnLine(object sender, DataReceivedEventArgs line) {
        if (!string.IsNullOrEmpty(line.Data)) series.Ingest(line.Data, Stopwatch.GetTimestamp());
    }
    bool HasEvents(bool refresh) {
        if (monitor != null) return true;
        if (native == null) {
            if (eligible.Count == 0) return false;
            native = new NativeFrames(series);
            refresh = true;
        }
        if (refresh) native.Targets(eligible, target);
        return native.Enabled;
    }
    internal void Poll(SensorInfo result) {
        if (closed) return;
        try {
            IntPtr hwnd = GetForegroundWindow();
            uint pid = 0;
            if (hwnd != IntPtr.Zero) GetWindowThreadProcessId(hwnd, out pid);
            long now = Stopwatch.GetTimestamp();
            bool changed = pid != target || hwnd != focus;
            bool refresh = changed || RetryOwners(now) || now - lastTree >= Hz * 2;
            if (refresh) {
                string exe = GetName(pid, out executable);
                browser = AudioWindow.IsBrowser(exe);
                if (changed) BeginOwners(exe,now);
                eligible = FindOwners(pid, exe);
                focus = hwnd; target = pid; name = exe; lastTree = now;
                ClearHandles();
                if (changed) { samples.Clear(); hold.Clear(); lastLabel=null; lastIcon=null; }
                series.SetTargets(eligible, changed, now);
            }
            if (!launched) Start();
            if (monitor != null && monitor.HasExited) { CloseMonitor(); hold.Clear(); }
            bool events = HasEvents(refresh);
            if (pid == 0 || GetForegroundWindow() != hwnd) { hold.Clear(); return; }
            // Tabs can change without a new window. Native apps reuse their
            // label and icon between process-tree refreshes.
            if (refresh || lastLabel == null || browser) {
                string label;
                byte[] image;
                AudioWindow.GetArtwork(hwnd, name, executable, out label, out image);
                if (label=="Codex" || String.Equals(name,"codex",StringComparison.OrdinalIgnoreCase)) {
                    label="Codex";
                    image=StoreProfile.LocalGraphic("apps/codex.png") ?? image;
                }
                if (GetForegroundWindow() != hwnd) { lastLabel=null; hold.Clear(); return; }
                if (lastLabel != label) {
                    // Same HWND can now show another browser site. A delayed
                    // batch from the previous tab must not seed the new rate.
                    if (lastLabel != null) {samples.Clear();series.SetTargets(eligible,true,now);}
                    hold.Clear();
                }
                lastLabel=label;
                lastIcon=image == null || ReferenceEquals(image, AudioWindow.IconBytes("volume")) ?
                    Fallback : image;
            }
            result.App = lastLabel;
            result.Icon = lastIcon;
            long received = 0;
            double fps = events ? series.Rate(now, out received, monitor == null) : double.NaN;
            // Fortnite gets bursts of ETW frames. Preserve a recent ETW value
            // ahead of a lower-frequency desktop flip count, only in this game.
            bool retained=false;
            if (events && lastLabel == "Fortnite") {
                bool missing=double.IsNaN(fps);
                fps=hold.PreferGame(fps,received,now);
                retained=missing && !double.IsNaN(fps);
            }
            if (double.IsNaN(fps)) {fps=DriverRate(now);received=now;}
            else samples.Clear();
            if (!double.IsNaN(fps)) ownerRetry=0;
            if (!retained) fps=hold.Display(fps,now,received);
            if (GetForegroundWindow() == hwnd) result.Fps = fps;
            else { result.App = ""; result.Icon = null; hold.Clear(); }
        } catch { hold.Clear(); result.Fps = double.NaN; }
    }

    void CloseMonitor() {
        Process own = monitor;
        monitor = null;
        try {
            if (own == null) return;
            own.OutputDataReceived -= OnLine;
            try {
                if (StoreProfile.ExternalHelpers && !own.HasExited && verifiedTool != null) {
                    using (Process stop = Process.Start(Command("--session_name " + session + " --terminate_existing_session"))) {
                        if (stop != null) {
                            job.Track(stop);
                            if (!stop.WaitForExit(1500)) stop.Kill();
                        }
                    }
                }
            } catch { }
            try { if (!own.WaitForExit(1200)) own.Kill(); } catch { }
        } finally {
            if (own != null) own.Dispose();
            if (verifiedTool != null) { verifiedTool.Dispose(); verifiedTool = null; }
        }
    }
    public void Dispose() {
        if (closed) return;
        closed = true;
        ClearHandles();
        if (native != null) native.Dispose();
        try { CloseMonitor(); } finally { if (job != null) job.Dispose(); }
    }
}

// Holds only the display. A held FPS value is never a new measurement.
internal sealed class FrameDisplay
{
    // Keep source preference independent of the last displayed measurement.
    // Reusing the last game sample must not reset the idle deadline.
    static readonly long GameTicks=Stopwatch.Frequency*23/10;
    static readonly long IdleTicks=Stopwatch.Frequency*5;
    long gameUntil,displayUntil;
    double game=double.NaN,display=double.NaN;
    internal void Clear(){game=display=double.NaN;gameUntil=displayUntil=0;}
    internal double PreferGame(double rate,long received,long now){
        if(!double.IsNaN(rate)){game=rate;gameUntil=received+GameTicks;}
        if(now>=gameUntil)game=double.NaN;
        return game;
    }
    internal double Display(double rate,long now,long received){
        if(!double.IsNaN(rate)&&rate>0&&rate<10000){
            display=rate;
            displayUntil=(received>0?received:now)+IdleTicks;
        }
        if(now>=displayUntil)display=double.NaN;
        return display;
    }
}

// Applications can swap render surfaces during a game. Only the fastest
// individual chain contributes to the rate, never a sum of game and overlay.
internal sealed class PresentSeries
{
    // Look up an address directly in the CSV row. Only a new chain needs
    // an owned copy, so normal frame processing retains no application names.
    struct ChainId : IEquatable<ChainId> {
        readonly uint pid;
        readonly ulong swap;
        readonly string text;
        readonly int offset, length;
        public ChainId(uint process, string row, int start, int count) {
            pid=process; text=row; offset=start; length=count; swap=0;
        }
        public ChainId(uint process, ulong pointer) {
            pid=process; swap=pointer; text=null; offset=length=0;
        }
        public ChainId Copy() { return text==null ? this : new ChainId(pid,text.Substring(offset,length),0,length); }
        public bool Equals(ChainId other) {
            if (text==null || other.text==null) return text==other.text && pid==other.pid && swap==other.swap;
            return pid==other.pid && length==other.length &&
                String.CompareOrdinal(text,offset,other.text,other.offset,length)==0;
        }
        public override bool Equals(object obj) { return obj is ChainId && Equals((ChainId)obj); }
        public override int GetHashCode() {
            int hash=unchecked((int)pid) ^ swap.GetHashCode();
            for(int i=offset;i<offset+length;i++) hash=unchecked(hash*31+text[i]);
            return hash;
        }
    }
    sealed class Chain {
        public uint pid;
        public long last, received;
        public readonly Queue<long> points = new Queue<long>();
    }
    readonly object gate = new object();
    readonly Dictionary<ChainId, Chain> chains = new Dictionary<ChainId, Chain>();
    static readonly long Hz = Stopwatch.Frequency;
    static readonly long FrameWindow = Hz / 2;
    HashSet<uint> eligible = new HashSet<uint>();
    readonly List<ChainId> retired = new List<ChainId>();
    long switchTime;
    int processCol = -1, chainCol = -1, qpcCol = -1, dropCol = -1;
    bool qpcAtEnd;
    readonly bool trackDisplay;

    // Legacy files tracked dropped frames. Our --no_track_display command
    // deliberately measures all submissions, even if the screen is slower.
    internal PresentSeries(bool trackDisplay = true) { this.trackDisplay = trackDisplay; }
    internal void SetTargets(HashSet<uint> next, bool changed, long now) {
        lock (gate) {
            if (changed) { chains.Clear(); switchTime = now; }
            eligible = next;
        }
    }
    static int Col(string[] list, string key) {
        for (int i = 0; i < list.Length; i++)
            if (String.Equals(list[i].Trim(' ', '"', '\uFEFF'), key, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // The .NET Framework parsers would allocate a substring per number.
    static bool Number(string row, int start, int end, out long value) {
        value=0;
        while(start<end && Char.IsWhiteSpace(row[start])) start++;
        while(end>start && Char.IsWhiteSpace(row[end-1])) end--;
        if(start<end && row[start]=='+') start++;
        if(start==end) return false;
        for(int i=start;i<end;i++) {
            int digit=row[i]-'0';
            if(digit<0 || digit>9 || value>long.MaxValue/10 ||
                (value==long.MaxValue/10 && digit>long.MaxValue%10)) return false;
            value=value*10+digit;
        }
        return true;
    }

    internal void Ingest(string line, long now) {
        if (string.IsNullOrEmpty(line) || line.Length>8192) return;
        lock (gate) {
            if (processCol < 0 || line.IndexOf("SwapChainAddress", StringComparison.OrdinalIgnoreCase) >= 0) {
                string[] fields = line.Split(',');
                int p = Col(fields, "ProcessID");
                if (p < 0) return;
                processCol = p;
                chainCol = Col(fields, "SwapChainAddress");
                qpcCol = Col(fields, "QPCTime");
                if (qpcCol < 0) qpcCol = Col(fields, "CPUStartQPC");
                dropCol = trackDisplay ? Col(fields, "Dropped") : -1;
                qpcAtEnd = qpcCol == fields.Length - 1;
                return;
            }
            if (qpcCol < 0 || chainCol < 0) return;
            int last = Math.Max(Math.Max(processCol, chainCol), Math.Max(qpcCol, dropCol));
            int start = 0;
            int address = 0, length = 0;
            uint pid = 0;
            long time = 0;
            for (int i = 0; i <= last; i++) {
                if (start >= line.Length) return;
                int end;
                if (i==0 && line[0]=='"') {
                    end = line.IndexOf("\",",StringComparison.Ordinal);
                    if (end < 0) return;
                    end++;
                } else end = line.IndexOf(',',start);
                if (end < 0) end = line.Length;
                if (i==processCol) {
                    long process;
                    if (!Number(line,start,end,out process) || process>uint.MaxValue) return;
                    pid=(uint)process;
                    if (!eligible.Contains(pid)) return;
                } else if (i==chainCol) {
                    if (end<=start || end-start>32) return;
                    address = start;
                    length = end-start;
                } else if (i==qpcCol) {
                    // Localized decimal columns may contain extra commas.
                    if (qpcAtEnd) { start = line.LastIndexOf(',') + 1; end = line.Length; }
                    if (!Number(line,start,end,out time)) return;
                } else if (i==dropCol && line.Substring(start,end-start).Trim()=="1") return;
                start = end+1;
            }
            Add(new ChainId(pid,line,address,length),pid,time,now);
        }
    }
    internal void Present(uint pid, ulong swap, long time, long now) {
        lock (gate) {
            if (swap!=0 && eligible.Contains(pid)) Add(new ChainId(pid,swap),pid,time,now);
        }
    }
    void Add(ChainId key,uint pid,long time,long now) {
        if (time < switchTime || time < now - Hz * 2 || time > now + Hz / 10) return;
        Chain chain;
        if (!chains.TryGetValue(key, out chain)) {
            if (chains.Count >= 64) Purge(now);
            if (chains.Count >= 64) return;
            chain = new Chain { pid = pid };
            chains.Add(key.Copy(), chain);
        }
        if (time <= chain.last) return;
        Queue<long> points = chain.points;
        while (points.Count > 0 && (points.Peek() < time - FrameWindow || points.Count >= 8192)) points.Dequeue();
        points.Enqueue(time);
        chain.last = time;
        chain.received = now;
    }

    // Called under gate. Fortnite may replace swap chains when changing modes.
    void Purge(long now, bool native=false) {
        retired.Clear();
        foreach (var pair in chains) {
            if (!eligible.Contains(pair.Value.pid) || now - pair.Value.received > (native ? Hz*11/10 : Hz) ||
                (pair.Value.points.Count < 2 && now - pair.Value.last > Hz) ||
                now - pair.Value.last > 2 * Hz)
                retired.Add(pair.Key);
        }
        foreach (ChainId key in retired) chains.Remove(key);
    }

    internal double Rate(long now) {
        long received;
        return Rate(now, out received);
    }
    internal double Rate(long now, out long received, bool native=false) {
        lock (gate) {
            Purge(now,native);
            // A sparse foreground application may fill a DXGI buffer only
            // on ETW's one-second real-time flush, even at a 125 ms poll rate.
            long freshness=native ? Hz*11/10 : FrameWindow;
            received = 0;
            int best = 0;
            foreach (Chain chain in chains.Values) {
                if (chain.points.Count < 2 || now - chain.received > freshness) continue;
                long duration = chain.last - chain.points.Peek();
                if (duration <= 0) continue;
                double fps = (chain.points.Count - 1) * (double)Hz / duration;
                if (fps < 0.5 || fps >= 10000) continue;
                int measured = (int)Math.Round(fps);
                if (measured > best || (measured == best && chain.received > received)) {
                    best = measured;
                    received = chain.received;
                }
            }
            return best > 0 ? best : double.NaN;
        }
    }
}
}
