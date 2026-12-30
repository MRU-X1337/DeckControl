using System.IO.MemoryMappedFiles;
using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeckControl
{
    // Unnamed private job. Closing its last handle (including on a host crash)
    // reaps only the helper processes started by this instance.
    internal sealed class SensorJob : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Limits
        {
            public long Time, JobTime;
            public uint Flags;
            public UIntPtr Min, Max;
            public uint ProcessLimit;
            public UIntPtr Affinity;
            public uint Priority, Schedule;
            public ulong Read, Write, Other, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMem, JobMem, PeakProcessMem, PeakJobMem;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(SafeFileHandle h, int kind, ref Limits data, int bytes);
        [DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(SafeFileHandle h, IntPtr process);
        readonly SafeFileHandle job;
        internal SensorJob()
        {
            job = CreateJobObject(IntPtr.Zero, null);
            var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!job.IsInvalid && !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits))))
                job.Dispose();
        }
        internal bool Track(Process owner)
        {
            return !job.IsClosed && !job.IsInvalid && AssignProcessToJobObject(job, owner.Handle);
        }
        public void Dispose() { job.Dispose(); }
    }

    // The local reader never launches HWiNFO or enables sharing. Poll on the
    // hardware cadence with its own one-second throttle to avoid extra IO.
    internal sealed class TemperatureBridge : IDisposable
    {
        readonly HwSensors sensors = new HwSensors();
        readonly NativeTemperatures extra = new NativeTemperatures();
        double cpu = double.NaN, ram = double.NaN;
        double publishedCpu = double.NaN, publishedRam = double.NaN;
        string previous;

        internal static double Parse(string value)
        {
            int n;
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out n) &&
                n > 0 && n <= 135 ? n : double.NaN;
        }
        void TakeLine(string line)
        {
            if (ReferenceEquals(previous, line)) return;
            previous = line;
            string[] parts = line.Split('|');
            publishedCpu = parts.Length == 3 ? Parse(parts[0]) : double.NaN;
            publishedRam = parts.Length == 3 ? Parse(parts[1]) : double.NaN;
        }
        internal void Maintain(long now)
        {
            TakeLine(sensors.Poll());
            // Never retain an old supplemental value just because the source
            // still reports the same missing-sensor marker.
            cpu = publishedCpu; ram = publishedRam;
            extra.Supplement(now,ref cpu,ref ram);
        }
        internal void Read(out double cpuTemp, out double ramTemp)
        {
            cpuTemp = cpu;
            ramTemp = ram;
        }
        public void Dispose()
        {
            extra.Dispose(); sensors.Dispose();
            previous = null;
            cpu = ram = publishedCpu = publishedRam = double.NaN;
        }
    }

// HWiNFO64 only. Read-only Gadget output first, existing shared memory second.
// One instance per sensor page. Call Poll on the frame thread; it throttles itself.
internal sealed class HwSensors : IDisposable {
    const string Empty = "-|-|unavailable";
    const string KeyName = @"SOFTWARE\HWiNFO64\VSB";
    const string MapName = @"Global\HWiNFO_SENS_SM2";
    const int Live = 0x53695748; // "HWiS", packed little-endian SM2 header
    const long UnixEpoch = 621355968000000000L;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    static readonly Regex Cpu = new Regex(@"^(?:CPU[- ]?(?:package|paket)(?:[- ]?(?:temperature?|temp\.?))?|(?:temperature?|temp\.?)\s*CPU[- ]?(?:package|paket))$", Opt);
    static readonly Regex RamGroup = new Regex(@"\b(?:DIMM|SODIMM|SO-DIMM|SDRAM|DDR[3456])\b", Opt);
    static readonly Regex Slot = new Regex(@"\b(?:DIMM|SODIMM|SO-DIMM)\s*\[?#?(\d{1,2})\b",Opt);
    static readonly Regex Ram = new Regex(@"^(?:(?:SPD[- ]?Hub|DIMM(?:\s*\[#?\d+\])?|Module?|Speichermodul|DRAM|RAM)[- ]?)?(?:temperature?|temp\.?)$", Opt);
    static readonly Regex Temp = new Regex(@"^\s*([-+]?[0-9]{1,3}(?:[.,][0-9]+)?)\s*(?:\u00b0\s*)?([CF])\s*$", Opt);
    string last = Empty;
    long next, nextMap;
    bool closed;

    internal sealed class Sample {
        int cpu = -1, rank = -1, ram = -1, count;
        ulong seen;
        public bool Complete { get { return cpu >= 0 && count >= 2; } }
        public void Add(string group, string label, double n, string unit) {
            unit = unit.Trim().TrimStart('\u00b0').Trim().ToUpperInvariant();
            if (unit == "F") n = (n - 32) / 1.8;
            else if (unit != "C") return;
            if (!(n > 0 && n <= 135)) return; // Also rejects NaN, infinity and invalid sentinels.
            int value = (int)Math.Round(n, MidpointRounding.AwayFromZero);
            group = group.Trim(); label = label.Trim();
            if (group.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) && Cpu.IsMatch(label)) {
                int r = group.IndexOf("DTS", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 1;
                if (r > rank || (r == rank && value > cpu)) { cpu = value; rank = r; }
            } else if (Ram.IsMatch(label) && RamGroup.IsMatch(group)) {
                var match=Slot.Match(group);
                if(!match.Success)match=Slot.Match(label);
                if(!match.Success)return;
                int slot;
                if(!int.TryParse(match.Groups[1].Value,NumberStyles.None,Inv,out slot)||slot>=64)return;
                ulong bit=1UL<<slot;
                if((seen&bit)==0){seen|=bit;count++;}
                ram = Math.Max(ram, value);
            }
        }
        public void Gadget(string group, string label, string formatted, string raw) {
            // The numeric value alone carries no unit. Never mistake a voltage or power sensor for degrees.
            Match m = Temp.Match(formatted.Replace("\u2103","C").Replace("\u2109","F"));
            if (!m.Success) return;
            double n, exact;
            if (!Number(m.Groups[1].Value, out n)) return;
            if (Number(raw, out exact) && Math.Abs(exact - n) < 0.51) n = exact;
            Add(group, label, n, m.Groups[2].Value);
        }
        static bool Number(string value, out double n) {
            return double.TryParse(value.Trim().Replace(',','.'), NumberStyles.AllowDecimalPoint |
                NumberStyles.AllowLeadingSign, Inv, out n);
        }
        public string Result(Sample fallback) {
            int c = cpu, r = ram, k = count;
            string source = "vsb";
            if (fallback != null) {
                bool useCpu = c < 0 && fallback.cpu >= 0;
                bool useRam = fallback.count > k;
                if (useCpu || useRam) {
                    source = (c >= 0 || (!useRam && r >= 0)) ? "mixed" : "sm2";
                    if (useCpu) c = fallback.cpu;
                    if (useRam) { r = fallback.ram; k = fallback.count; }
                }
            }
            // This profile needs the warmer of two modules. One reading or
            // multiple exports of the same slot cannot represent both.
            if (k < 2) r = -1;
            if (c < 0 && r < 0) return Empty;
            return (c < 0 ? "-" : c.ToString(Inv)) + "|" + (r < 0 ? "-" : r.ToString(Inv))
                + "|" + source + "-" + k.ToString(Inv);
        }
    }

    [DllImport("advapi32.dll", EntryPoint="RegQueryInfoKeyW", ExactSpelling=true)]
    static extern int QueryInfo(SafeRegistryHandle key, IntPtr a, IntPtr b, IntPtr c,
        IntPtr d, IntPtr e, IntPtr f, IntPtr g, IntPtr h, IntPtr i, IntPtr j, out long stamp);
    static long LastWrite(RegistryKey k) {
        IntPtr p = IntPtr.Zero;
        long stamp;
        return QueryInfo(k.Handle, p,p,p,p,p,p,p,p,p,p, out stamp)==0 ? stamp : 0;
    }
    static string Value(RegistryKey k, string name) {
        return Convert.ToString(k.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames), Inv) ?? "";
    }
    internal static bool Fresh(long elapsedTicks) {
        return elapsedTicks >= -TimeSpan.TicksPerSecond && elapsedTicks <= 10 * TimeSpan.TicksPerSecond;
    }
    static Sample Gadget(RegistryKey root) {
        try {
            using (RegistryKey k = root.OpenSubKey(KeyName, false)) {
                if (k == null) return null;
                long stamp = LastWrite(k);
                if (!Fresh(DateTime.UtcNow.ToFileTimeUtc() - stamp)) return null;
                var s = new Sample();
                // Index numbers can have gaps after changing the selected sensors.
                foreach (string key in k.GetValueNames()) {
                    int index;
                    if (!key.StartsWith("Label", StringComparison.OrdinalIgnoreCase) ||
                        !int.TryParse(key.Substring(5), NumberStyles.None, Inv, out index)) continue;
                    string i = index.ToString(Inv);
                    s.Gadget(Value(k, "Sensor"+i), Value(k,key), Value(k,"Value"+i), Value(k,"ValueRaw"+i));
                }
                return stamp == LastWrite(k) ? s : null;
            }
        } catch { return null; }
    }

    static string Field(MemoryMappedViewAccessor view, long pos, int len, byte[] buf) {
        int n = view.ReadArray(pos, buf, 0, len);
        int end = Array.IndexOf<byte>(buf,0,0,n);
        return Encoding.Default.GetString(buf,0,end < 0 ? n : end);
    }
    internal static Sample Memory(MemoryMappedViewAccessor v) {
        // HWiNFO SM2 interface v1/v2. v2 appends UTF-8 fields; original offsets stay in place.
        if (v.Capacity < 44 || v.ReadInt32(0)!=Live) return null;
        int version=v.ReadInt32(4);
        if (version!=1 && version!=2) return null;
        long poll = v.ReadInt64(12);
        long now = (DateTime.UtcNow.Ticks - UnixEpoch) / TimeSpan.TicksPerSecond;
        if (poll < now - 10 || poll > now + 1) return null;
        long so=v.ReadUInt32(20), ss=v.ReadUInt32(24), ns=v.ReadUInt32(28);
        long ro=v.ReadUInt32(32), rs=v.ReadUInt32(36), nr=v.ReadUInt32(40);
        if (so<44 || ns>4096 || nr>65536 || ss<264 || ss>8192 || rs<316 || rs>8192 ||
            ro<so+ss*ns || ro+rs*nr>v.Capacity) return null;
        var s = new Sample();
        byte[] buf = new byte[128];
        string[] names = new string[ns];
        for (long j=0; j<nr; j++) {
            long p=ro+j*rs;
            if (v.ReadInt32(p)!=1) continue; // SENSOR_TYPE_TEMP
            uint id=v.ReadUInt32(p+4);
            if(id>=ns) continue;
            if(names[id]==null) names[id]=Field(v,so+ss*id+8,128,buf);
            string label=Field(v,p+12,128,buf);
            string unit=Field(v,p+268,16,buf);
            s.Add(names[id],label,v.ReadDouble(p+284),unit);
        }
        return v.ReadInt32(0)==Live && v.ReadInt64(12)==poll ? s : null;
    }
    static Sample Shared() {
        try {
            // Never keep a stale mapping around if its publisher exits or disables sharing.
            using(var m=MemoryMappedFile.OpenExisting(MapName,MemoryMappedFileRights.Read))
            using(var v=m.CreateViewAccessor(0,0,MemoryMappedFileAccess.Read)) return Memory(v);
        } catch { return null; }
    }
    public string Poll() {
        if (closed) return Empty;
        long now = Stopwatch.GetTimestamp();
        if (now < next) return last;
        next = now + Stopwatch.Frequency;
        try {
            Sample s = Gadget(Registry.CurrentUser) ?? Gadget(Registry.LocalMachine) ?? new Sample();
            Sample other=null;
            if(!s.Complete&&now>=nextMap){
                other=Shared();
                // A missing mapping throws on open. Back off when absent.
                if(other==null)nextMap=now+10*Stopwatch.Frequency;
            }
            return last = s.Result(other);
        } catch { return last = Empty; }
    }
    public void Dispose() { closed = true; last = Empty; }
}

}
