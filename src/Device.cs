// Windows HID transport for Stream Deck + (20GBD9901). No feature reports.
// https://docs.elgato.com/streamdeck/hid/stream-deck-plus/
// https://docs.elgato.com/streamdeck/hid/general/
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace DeckControl
{
    // The callbacks run on one worker thread. Callers should dispatch slow work.
    internal sealed class DeckDevice : IDisposable
    {
        public event Action<int, bool> Key;
        public event Action<int, bool> Press;
        public event Action<int, int> Turn;
        public event Action<int, int, bool> Touch;
        public event Action<int, int, int, int> Swipe;
        public event Action<bool> Connection;

        private readonly object gate = new object();
        private readonly ManualResetEvent stopping = new ManualResetEvent(false);
        private readonly AutoResetEvent changed = new AutoResetEvent(false);
        private readonly bool[] buttons = new bool[8], dials = new bool[4];
        private readonly Images images = new Images();
        private Thread worker;
        private bool disposed;
        private volatile bool connected;
        private volatile string reason = "";
        internal long Report {get;private set;}
        public bool Connected { get { return connected; } }
        public string LastError { get { return reason; } }

        public void Start()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("DeckDevice");
                if (worker != null) return;
                worker = new Thread(Run) { IsBackground = true, Name = "Stream Deck + HID" };
                worker.Start();
            }
        }

        public void Dispose()
        {
            Thread t;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                stopping.Set();
                t = worker;
            }
            if (t == null) ReleaseEvents();
            else if (t != Thread.CurrentThread) t.Join(2000);
        }

        private void ReleaseEvents()
        {
            stopping.Dispose();
            changed.Dispose();
        }

        public void SetKey(int index, byte[] jpeg)
        {
            if ((uint)index >= 8) throw new ArgumentOutOfRangeException("index");
            Queue(index, jpeg);
        }

        public void SetStrip(int x, int w, byte[] jpeg)
        {
            if (w == 800 && x == 0) Queue(8, jpeg);
            else if (w == 200 && x >= 0 && x <= 600 && x % 200 == 0)
                Queue(9 + x / 200, jpeg);
            else throw new ArgumentException("Erwartet 800×100 oder eines von vier Feldern mit 200×100 Pixeln.");
        }

        private void Queue(int slot, byte[] jpeg)
        {
            if (jpeg == null || jpeg.Length < 4 || jpeg.Length > 1024 * 1024 ||
                jpeg[0] != 255 || jpeg[1] != 216) throw new ArgumentException("JPEG erwartet.", "jpeg");
            lock (gate)
            {
                if (!disposed && images.Update(slot, jpeg)) changed.Set();
            }
        }

        // Slots 0–7 are keys, 8 is the whole LCD strip, 9–12 are LCD quadrants.
        // Full frames replace all older partials. Replaying a full frame must
        // precede any newer partials, even after an interrupted USB transfer.
        internal sealed class Images
        {
            private readonly byte[][] data = new byte[13][];
            private int dirty, cursor;

            private static bool Same(byte[] a, byte[] b)
            {
                if (a == null || a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
                return true;
            }

            public bool Update(int slot, byte[] jpeg)
            {
                bool patches = slot == 8 && (data[9] != null || data[10] != null ||
                                               data[11] != null || data[12] != null);
                if (!patches && Same(data[slot], jpeg)) return false;
                if (slot == 8)
                {
                    Array.Clear(data, 9, 4);
                    dirty &= 0x1FF;
                }
                data[slot] = (byte[])jpeg.Clone();
                bool signal = dirty == 0;
                dirty |= 1 << slot;
                return signal;
            }

            public void Reset(){Array.Clear(data,0,data.Length);dirty=cursor=0;}
            public void Replay()
            {
                cursor = dirty = 0;
                for (int n = 0; n < data.Length; ++n)
                    if (data[n] != null) dirty |= 1 << n;
            }

            public byte[] Take(out int slot)
            {
                slot = -1;
                if (dirty == 0) return null;
                while ((dirty & (1 << cursor)) == 0) cursor = (cursor + 1) % data.Length;
                slot = cursor > 8 && (dirty & (1 << 8)) != 0 ? 8 : cursor;
                dirty &= ~(1 << slot);
                cursor = (slot + 1) % data.Length;
                return data[slot];
            }
        }

        private static int Word(byte[] b, int i) { return b[i] | (b[i + 1] << 8); }
        private static void Put(byte[] b, int i, int v)
        {
            b[i] = unchecked((byte)v);
            b[i + 1] = (byte)(v >> 8);
        }

        // Reuse the same 1024-byte report until the current JPEG is complete.
        internal static int Packet(byte[] b, int slot, byte[] jpeg, int part)
        {
            bool partial = slot > 8;
            int header = partial ? 16 : 8, max = 1024 - header;
            int from = part * max, count = Math.Min(jpeg.Length - from, max);
            if (count <= 0) throw new ArgumentOutOfRangeException("part");
            bool last = from + count == jpeg.Length;
            b[0] = 2;
            if (partial)
            {
                b[1] = 0x0C;
                Put(b, 2, (slot - 9) * 200);
                Put(b, 4, 0);
                Put(b, 6, 200);
                Put(b, 8, 100);
                b[10] = last ? (byte)1 : (byte)0;
                Put(b, 11, part);
                Put(b, 13, count);
                b[15] = 0;
            }
            else
            {
                b[1] = slot == 8 ? (byte)0x0B : (byte)7;
                b[2] = slot == 8 ? (byte)0 : (byte)slot;
                b[3] = last ? (byte)1 : (byte)0;
                Put(b, 4, count);
                Put(b, 6, part);
            }
            Buffer.BlockCopy(jpeg, from, b, header, count);
            if (count < max) Array.Clear(b, header + count, max - count);
            return count;
        }

        private static void Edges(byte[] b, int from, bool[] old, Action<int, bool> notify)
        {
            for (int i = 0; i < old.Length; ++i)
            {
                if (b[from + i] > 1) continue;
                bool down = b[from + i] == 1;
                if (down == old[i]) continue;
                old[i] = down;
                if (notify != null) notify(i, down);
            }
        }

        internal void Input(byte[] b, int length)
        {
            if (length < 4 || length > b.Length || b[0] != 1) return;
            int size = Word(b, 2);
            if (size > length - 4) return;
            Report++;
            if (b[1] == 0 && size >= 8)
                Edges(b, 4, buttons, Key);
            else if (b[1] == 3 && size >= 5)
            {
                if (b[4] == 0) Edges(b, 5, dials, Press);
                else if (b[4] == 1)
                {
                    var rotate = Turn;
                    if (rotate != null)
                        for (int i = 0; i < 4; ++i)
                            if (b[i + 5] != 0) rotate(i, unchecked((sbyte)b[i + 5]));
                }
            }
            else if (b[1] == 2 && size >= 6)
            {
                int x = Word(b, 6), y = Word(b, 8);
                if (x >= 800 || y >= 100) return;
                if (b[4] == 1 || b[4] == 2)
                {
                    var tap = Touch;
                    if (tap != null) tap(x, y, b[4] == 2);
                }
                else if (b[4] == 3 && size >= 10)
                {
                    int endX = Word(b, 10), endY = Word(b, 12);
                    var flick = Swipe;
                    if (endX < 800 && endY < 100 && flick != null) flick(x, y, endX, endY);
                }
            }
        }

        private void Status(bool on)
        {
            if (on == connected) return;
            connected = on;
            var notify = Connection;
            try { if (notify != null) notify(on); }
            catch (Exception ex) { Trace.WriteLine(ex.Message); }
        }

        private void Run()
        {
            try
            {
                while (!stopping.WaitOne(0))
                {
                    try
                    {
                        if (Native.ElgatoActive()) reason = "Elgato Stream Deck läuft.";
                        else
                        {
                            int length;
                            using (var h = Native.TryOpen(out length))
                            {
                                if (h == null) reason = "Kein freies Stream Deck + gefunden.";
                                else if (!stopping.WaitOne(0) && !Native.ElgatoActive()) Serve(h, length);
                            }
                        }
                    }
                    catch (Exception ex) { reason = ex.Message; }
                    finally { Status(false); }
                    if (stopping.WaitOne(1800)) break;
                }
            }
            finally { ReleaseEvents(); }
        }

        private void Serve(SafeFileHandle h, int length)
        {
            using (var input = new Transfer(h, length))
            using (var output = new Transfer(h, 1024))
            {
                var wait = new WaitHandle[] { stopping, input.Ready, changed };
                var sent = new WaitHandle[] { stopping, output.Ready };
                Array.Clear(buttons, 0, buttons.Length);
                Array.Clear(dials, 0, dials.Length);
                // A new session must never show labels cached before a lock.
                lock (gate) images.Reset();
                input.Begin(true);
                reason = "";
                Status(true);
                var check = Stopwatch.StartNew();
                while (!stopping.WaitOne(0))
                {
                    if (check.ElapsedMilliseconds >= 1000)
                    {
                        if (Native.ElgatoActive()) { reason = "Elgato Stream Deck läuft."; return; }
                        check.Restart();
                    }
                    if (input.Ready.WaitOne(0))
                    {
                        // Check on the first input after a pause as well as once per second
                        // so a returning vendor app does not share a display-switch action.
                        if (check.ElapsedMilliseconds >= 150)
                        {
                            if (Native.ElgatoActive()) { reason = "Elgato Stream Deck läuft."; return; }
                            check.Restart();
                        }
                        int size = input.Finish();
                        if (size <= 0) throw new EndOfStreamException();
                        try { Input(input.Buffer, size); }
                        catch (Exception ex) { Trace.WriteLine(ex.Message); }
                        input.Begin(true);
                    }
                    int slot;
                    byte[] jpeg;
                    lock (gate) jpeg = images.Take(out slot);
                    if (jpeg == null)
                    {
                        int delay = (int)Math.Max(0L, 1000L - check.ElapsedMilliseconds);
                        WaitHandle.WaitAny(wait, delay);
                        continue;
                    }
                    for (int total = 0, part = 0; total < jpeg.Length; ++part)
                    {
                        total += Packet(output.Buffer, slot, jpeg, part);
                        output.Begin(false);
                        int signal = WaitHandle.WaitAny(sent, 1500);
                        if (signal == 0) return;
                        if (signal != 1) throw new TimeoutException("Stream Deck + reagiert nicht.");
                        if (output.Finish() != 1024) throw new IOException("USB-Übertragung unvollständig.");
                    }
                }
            }
        }

        // Each transfer owns a permanently pinned buffer and one OVERLAPPED.
        // Drain pending requests before releasing memory, including on unplug.
        private sealed class Transfer : IDisposable
        {
            internal readonly ManualResetEvent Ready = new ManualResetEvent(false);
            internal readonly byte[] Buffer;
            private readonly SafeFileHandle handle;
            private readonly IntPtr ov;
            private GCHandle pin;
            private bool pending;
            internal Transfer(SafeFileHandle h, int size)
            {
                handle = h;
                Buffer = new byte[size];
                pin = GCHandle.Alloc(Buffer, GCHandleType.Pinned);
                ov = Marshal.AllocHGlobal(3 * IntPtr.Size + 8);
                Marshal.WriteIntPtr(ov, 2 * IntPtr.Size + 8, Ready.SafeWaitHandle.DangerousGetHandle());
            }
            internal void Begin(bool read)
            {
                Ready.Reset();
                Marshal.WriteIntPtr(ov, 0, IntPtr.Zero);
                Marshal.WriteIntPtr(ov, IntPtr.Size, IntPtr.Zero);
                Marshal.WriteInt64(ov, 2 * IntPtr.Size, 0L);
                bool done = read
                    ? Native.ReadFile(handle, pin.AddrOfPinnedObject(), Buffer.Length, IntPtr.Zero, ov)
                    : Native.WriteFile(handle, pin.AddrOfPinnedObject(), Buffer.Length, IntPtr.Zero, ov);
                if (!done)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 997) throw new Win32Exception(error); // ERROR_IO_PENDING
                }
                pending = true;
                if (done) Ready.Set();
            }
            internal int Finish()
            {
                int bytes;
                bool ok = Native.GetOverlappedResult(handle, ov, out bytes, true);
                pending = false;
                if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
                return bytes;
            }
            public void Dispose()
            {
                if (pending)
                {
                    int unused;
                    Native.CancelIoEx(handle, ov);
                    Native.GetOverlappedResult(handle, ov, out unused, true);
                }
                Marshal.FreeHGlobal(ov);
                pin.Free();
                Ready.Dispose();
            }
        }

        private static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct InterfaceInfo
            {
                public int Size;
                public Guid Class;
                public int Flags;
                public UIntPtr Reserved;
            }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct ProcessEntry
            {
                public int Size, Usage, Id;
                public UIntPtr Heap;
                public int Module, Threads, Parent, Priority, Flags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            }
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
            private static extern bool Process32FirstW(SafeFileHandle snapshot, IntPtr data);
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
            private static extern bool Process32NextW(SafeFileHandle snapshot, IntPtr data);
            [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
            [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
            private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
            [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
            private static extern bool HidD_FreePreparsedData(IntPtr data);
            [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, IntPtr caps);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr parent, uint flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, int index, ref InterfaceInfo info);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceInfo info, IntPtr dst, int size, out int actual, IntPtr device);
            [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool ReadFile(SafeFileHandle h, IntPtr data, int length, IntPtr size, IntPtr ov);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool WriteFile(SafeFileHandle h, IntPtr data, int length, IntPtr size, IntPtr ov);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out int size, bool wait);
            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);

            // Read only executable names. This avoids allocating a managed
            // Process plus associated thread records for every system process.
            internal static bool ElgatoActive()
            {
                const string name = "StreamDeck.exe";
                int size = Marshal.SizeOf(typeof(ProcessEntry));
                int offset = Marshal.OffsetOf(typeof(ProcessEntry), "Name").ToInt32();
                using (SafeFileHandle snap = CreateToolhelp32Snapshot(2, 0))
                {
                    if (snap.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                    IntPtr block = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.WriteInt32(block, size);
                        if (!Process32FirstW(snap, block)) throw new Win32Exception(Marshal.GetLastWin32Error());
                        do
                        {
                            if ((Marshal.ReadInt16(block, offset) | 32) != 's') continue;
                            if (String.Equals(name, Marshal.PtrToStringUni(IntPtr.Add(block, offset)),
                                    StringComparison.OrdinalIgnoreCase)) return true;
                        } while (Process32NextW(snap, block));
                        int error = Marshal.GetLastWin32Error();
                        if (error != 18) throw new Win32Exception(error); // ERROR_NO_MORE_FILES
                        return false;
                    }
                    finally { Marshal.FreeHGlobal(block); }
                }
            }

            internal static SafeFileHandle TryOpen(out int inputLength)
            {
                inputLength = 0;
                Guid hid;
                HidD_GetHidGuid(out hid);
                IntPtr devices = SetupDiGetClassDevs(ref hid, null, IntPtr.Zero, 0x12);
                if (devices == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    InterfaceInfo item = new InterfaceInfo { Size = Marshal.SizeOf(typeof(InterfaceInfo)) };
                    for (int i = 0; SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref hid, i, ref item); ++i)
                    {
                        int size;
                        SetupDiGetDeviceInterfaceDetail(devices, ref item, IntPtr.Zero, 0, out size, IntPtr.Zero);
                        if (size < 8 || size > 65536) continue;
                        IntPtr detail = Marshal.AllocHGlobal(size);
                        string path;
                        try
                        {
                            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                            if (!SetupDiGetDeviceInterfaceDetail(devices, ref item, detail, size, out size, IntPtr.Zero)) continue;
                            path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                        }
                        finally { Marshal.FreeHGlobal(detail); }
                        if (path == null || path.IndexOf("vid_0fd9&pid_0084", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        // Shared read/write, OPEN_EXISTING, FILE_FLAG_OVERLAPPED.
                        var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                        bool valid = false;
                        try
                        {
                            if (h.IsInvalid) continue;
                            IntPtr data;
                            if (!HidD_GetPreparsedData(h, out data)) continue;
                            try
                            {
                                IntPtr caps = Marshal.AllocHGlobal(64); // HIDP_CAPS
                                try
                                {
                                    if (HidP_GetCaps(data, caps) != 0x110000) continue;
                                    inputLength = Marshal.ReadInt16(caps, 4);
                                    if (inputLength < 14 || inputLength > 1024 || Marshal.ReadInt16(caps, 6) != 1024) continue;
                                }
                                finally { Marshal.FreeHGlobal(caps); }
                            }
                            finally { HidD_FreePreparsedData(data); }
                            valid = true;
                            return h;
                        }
                        finally { if (!valid) h.Dispose(); }
                    }
                    return null;
                }
                finally { SetupDiDestroyDeviceInfoList(devices); }
            }
        }
    }
}
