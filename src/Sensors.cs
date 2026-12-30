using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeckControl
{
    // Unknown readings are NaN. A measured 0 % is different from a missing sensor.
    internal sealed class SensorInfo
    {
        public double Cpu = double.NaN, CpuTemp = double.NaN;
        public double Gpu = double.NaN, GpuTemp = double.NaN;
        public double Ram = double.NaN, RamTemp = double.NaN;
        public double Fps = double.NaN;
        public string App = "";
        public byte[] Icon;
    }

    internal interface IVisibleSensors : IDisposable
    {
        SensorInfo Sample(long milliseconds);
    }

    // The polling thread exists only while a hardware key is visible.
    // Start/Stop never wait for the NVIDIA driver or a child process on the UI thread.
    internal sealed class DeckSensors : IDisposable
    {
        readonly object gate = new object();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly Func<IVisibleSensors> factory;
        SensorInfo last = new SensorInfo();
        Thread worker;
        bool active, disposed;

        internal DeckSensors() : this(delegate { return new VisibleSensors(); }) { }
        internal DeckSensors(Func<IVisibleSensors> newSource) { factory = newSource; }
        internal void Start()
        {
            lock (gate) {
                if (disposed || active) return;
                active = true;
                if (worker != null) return;
                worker = new Thread(Poll) { IsBackground = true, Name = "DeckControl Sensors" };
                worker.Start();
            }
        }
        internal void Stop()
        {
            lock (gate) {
                if (!active) return;
                active = false;
                last = new SensorInfo();
                stop.Set();
            }
        }
        internal SensorInfo Read()
        {
            lock (gate) return last; // Snapshots are never mutated after publication.
        }
        void Poll()
        {
            while (true) {
                lock (gate) {
                    if (!active || disposed) {
                        worker = null;
                        if (disposed) stop.Dispose();
                        return;
                    }
                    stop.Reset();
                }
                try {
                    using (var source = factory()) {
                        var clock = Stopwatch.StartNew();
                        long next = 0;
                        while (!stop.WaitOne(0)) {
                            SensorInfo sample = source.Sample(clock.ElapsedMilliseconds);
                            lock (gate) {
                                if (active && !stop.WaitOne(0)) last = sample;
                            }
                            next += 125;
                            long now = clock.ElapsedMilliseconds;
                            if (next < now) next = now + 125; // Never catch up in a tight loop.
                            if (stop.WaitOne((int)(next - now))) break;
                        }
                    }
                } catch (Exception) {
                    lock (gate) last = new SensorInfo();
                    stop.WaitOne(3000);
                }
            }
        }
        public void Dispose()
        {
            Thread pending;
            lock (gate) {
                if (disposed) return;
                disposed = true;
                Stop();
                pending = worker;
                if (pending == null) stop.Dispose();
            }
            if (pending != null && pending != Thread.CurrentThread) pending.Join(4200);
        }
    }

    internal sealed class VisibleSensors : IVisibleSensors
    {
        readonly SystemLoad system = new SystemLoad();
        readonly NvidiaTelemetry gpu = new NvidiaTelemetry();
        readonly TemperatureBridge temps = new TemperatureBridge();
        readonly FrameMeter meter = new FrameMeter();
        long nextHardware;
        double load = double.NaN, ram = double.NaN, usage = double.NaN, temperature = double.NaN;
        public SensorInfo Sample(long milliseconds)
        {
            if (milliseconds >= nextHardware) {
                nextHardware = milliseconds - milliseconds % 500 + 500;
                system.Read(milliseconds, out load, out ram);
                gpu.Read(milliseconds, out usage, out temperature);
                temps.Maintain(milliseconds);
            }
            var sample = new SensorInfo {
                Cpu = load, Ram = ram, Gpu = usage, GpuTemp = temperature
            };
            temps.Read(out sample.CpuTemp, out sample.RamTemp);
            meter.Poll(sample);
            if (sample.Icon == null) sample.Icon = FrameMeter.Fallback;
            return sample;
        }
        public void Dispose()
        {
            try { temps.Dispose(); }
            finally { try { meter.Dispose(); } finally { gpu.Dispose(); } }
        }
    }

    internal sealed class SystemLoad
    {
        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
        [StructLayout(LayoutKind.Sequential)]
        struct Memory
        {
            public uint Length, Percentage;
            public ulong Total, Available, Page, AvailablePage, Virtual, AvailableVirtual, Extended;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory memory);
        long previous = -1;
        ulong oldTotal, oldIdle;
        internal double Load(long stamp, ulong total, ulong idle)
        {
            double value = double.NaN;
            if (previous >= 0 && stamp > previous && stamp - previous <= 2000 &&
                total > oldTotal && idle >= oldIdle && idle - oldIdle <= total - oldTotal) {
                ulong interval = total - oldTotal;
                value = Math.Round(100.0 * (interval - (idle - oldIdle)) / interval,
                    MidpointRounding.AwayFromZero);
            }
            oldTotal = total;
            oldIdle = idle;
            previous = stamp;
            return value;
        }
        internal void Read(long now, out double cpu, out double ram)
        {
            cpu = ram = double.NaN;
            ulong idle, kernel, user;
            // GetSystemTimes includes idle time in kernel. Never add idle twice.
            if (GetSystemTimes(out idle, out kernel, out user)) cpu = Load(now, kernel + user, idle);
            else previous = -1;
            Memory mem = new Memory { Length = (uint)Marshal.SizeOf(typeof(Memory)) };
            if (GlobalMemoryStatusEx(ref mem) && mem.Total > 0 && mem.Available <= mem.Total)
                ram = Math.Round(100.0 * (mem.Total - mem.Available) / mem.Total,
                                 MidpointRounding.AwayFromZero);
        }
    }

    // Prefer direct NVML. Some driver versions only expose a valid temperature
    // through the CLI; keep one watchdog-protected loop in that case.
    internal sealed class NvidiaTelemetry : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Utilization { public uint Gpu, Memory; }
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlInit_v2();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization sample);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint degrees);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int nvmlShutdown();
        readonly NvidiaLoop fallback = new NvidiaLoop();
        bool initialized;
        IntPtr device;
        long retry;
        internal void Read(long now, out double gpu, out double temp)
        {
            ReadDriver(now, out gpu, out temp);
            if (StoreProfile.NvidiaFallback && (double.IsNaN(gpu) || double.IsNaN(temp))) {
                fallback.Supplement(now, ref gpu, ref temp);
            } else fallback.Stop();
        }
        void ReadDriver(long now, out double gpu, out double temp)
        {
            gpu = temp = double.NaN;
            if (now < retry) return;
            try {
                if (!initialized) {
                    initialized = nvmlInit_v2() == 0;
                    if (!initialized || nvmlDeviceGetHandleByIndex_v2(0, out device) != 0 ||
                        device == IntPtr.Zero) {
                        retry = now + 15000;
                        ReleaseDriver();
                        return;
                    }
                }
                Utilization rates;
                uint degrees;
                if (nvmlDeviceGetUtilizationRates(device, out rates) == 0 && rates.Gpu <= 100)
                    gpu = rates.Gpu;
                if (nvmlDeviceGetTemperature(device, 0, out degrees) == 0 && degrees > 0 && degrees <= 125)
                    temp = degrees;
                if (!double.IsNaN(gpu) || !double.IsNaN(temp)) return;
            } catch (Exception) { }
            ReleaseDriver();
            retry = now + 15000;
        }
        public void Dispose()
        {
            try { fallback.Dispose(); } finally { ReleaseDriver(); }
        }
        void ReleaseDriver()
        {
            if (!initialized) return;
            initialized = false;
            try { nvmlShutdown(); } catch { }
            device = IntPtr.Zero;
        }
    }

    internal sealed class NvidiaLoop : IDisposable
    {
        readonly object gate = new object();
        SensorJob job;
        Process child;
        long retryAt, received;
        int backoff = 2000;
        double latestLoad = double.NaN, latestTemperature = double.NaN;

        static double Reading(string raw, int limit)
        {
            double value;
            string s = raw.Trim();
            if (s.Length == 0 || s.Length > 20 || s[0] == '.' || s[s.Length-1] == '.' ||
                !double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
                || !(value >= 0 && value <= limit)) return double.NaN;
            return Math.Round(value, MidpointRounding.AwayFromZero);
        }
        internal static bool Parse(string line, out double usage, out double temperature)
        {
            usage = temperature = double.NaN;
            if (string.IsNullOrEmpty(line) || line.Length > 80) return false;
            string[] parts = line.Split(',');
            if (parts.Length != 2) return false;
            usage = Reading(parts[0],100);
            temperature = Reading(parts[1],125);
            return !double.IsNaN(usage) || !double.IsNaN(temperature);
        }
        void TakeLine(object sender, DataReceivedEventArgs line)
        {
            double gpu, temp;
            if (!Parse(line.Data, out gpu, out temp)) return;
            lock (gate) {
                if (!ReferenceEquals(sender, child)) return;
                latestLoad = gpu;
                latestTemperature = temp;
                received = Stopwatch.GetTimestamp();
            }
        }
        internal void Supplement(long now, ref double load, ref double temperature)
        {
            if (!StoreProfile.NvidiaFallback) return;
            try {
                if (child == null) {
                    if (now < retryAt) return;
                    var info = new ProcessStartInfo {
                        FileName = Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),
                        WorkingDirectory = Environment.SystemDirectory,
                        Arguments = "-i 0 --query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits --loop-ms=500",
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    job = new SensorJob();
                    child = new Process { StartInfo = info };
                    child.OutputDataReceived += TakeLine;
                    received = Stopwatch.GetTimestamp();
                    if (!child.Start() || !job.Track(child)) { Retry(now); return; }
                    child.BeginOutputReadLine();
                    child.BeginErrorReadLine();
                    return;
                }
                if (child.HasExited) { Retry(now); return; }
                lock (gate) {
                    if (Stopwatch.GetTimestamp() - received <= Stopwatch.Frequency * 5 / 2) {
                        if (double.IsNaN(load)) load = latestLoad;
                        if (double.IsNaN(temperature)) temperature = latestTemperature;
                        if (!double.IsNaN(latestLoad) || !double.IsNaN(latestTemperature)) backoff = 2000;
                        return;
                    }
                }
            } catch { }
            Retry(now);
        }
        void Retry(long now)
        {
            Stop();
            retryAt = now + backoff;
            backoff = Math.Min(30000, 2 * backoff);
        }
        internal void Stop()
        {
            if (child == null && job == null) return;
            Process previous;
            lock (gate) {
                previous = child;
                child = null;
                latestLoad = latestTemperature = double.NaN;
            }
            if (previous != null) {
                previous.OutputDataReceived -= TakeLine;
                try { if (!previous.HasExited) previous.Kill(); } catch { }
                previous.Dispose();
            }
            if (job != null) { job.Dispose(); job = null; }
        }
        public void Dispose() { Stop(); }
    }
}
