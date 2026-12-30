using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Browser titles are matched locally, never stored or sent to Stream Deck.
namespace DeckControl {
internal sealed class AudioWindow
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint rights, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    internal static string Exe(int pid) {
        IntPtr handle=OpenProcess(0x1000,false,pid);
        if(handle==IntPtr.Zero) return "";
        try {
            int length=2048;
            var path=new StringBuilder(length);
            return QueryFullProcessImageName(handle,0,path,ref length)?path.ToString():"";
        } finally { CloseHandle(handle); }
    }

    static readonly HashSet<string> Browsers=new HashSet<string>{
        "chrome","msedge","firefox","opera","opera_gx","brave","vivaldi","chromium","waterfox","zen","arc"
    };
    internal static bool IsBrowser(string process) {
        return Browsers.Contains((process??"").ToLowerInvariant());
    }
    static readonly Dictionary<string,string> Brands=new Dictionary<string,string>{
        {"whatsapp.root","whatsapp"},{"whatsapp","whatsapp"},{"whatsappdesktop","whatsapp"},{"whatsapp.beta","whatsapp"},
        {"ms-teams","teams"},{"teams","teams"},{"msteams","teams"},{"teams2","teams"},
        {"discord","discord"},{"discordptb","discord"},{"discordcanary","discord"},
        {"spotify","spotify"},{"netflix","netflix"},{"primevideo","primevideo"},{"twitch","twitch"},
        {"brotato","brotato"},{"brotato.x86_64","brotato"},
        {"fortnite","fortnite"},{"fortniteclient","fortnite"},{"fortnitelauncher","fortnite"},
        {"fortnitebootstrapper","fortnite"},{"fortniteclient-win64-shipping","fortnite"},
        {"cs2","counterstrike"},{"csgo","counterstrike"},{"cstrike","counterstrike"},
        {"cod","callofduty"},{"codhq","callofduty"},{"cod_hq","callofduty"},
        {"modernwarfare","callofduty"},{"modernwarfare2","callofduty"},{"modernwarfare3","callofduty"},
        {"blackopscoldwar","callofduty"},{"blackops3","callofduty"},{"blackops4","callofduty"},
        {"codmodernwarfare","callofduty"},{"codwarzone","callofduty"},{"callofduty","callofduty"}
    };
    static readonly Dictionary<string,string> Labels=new Dictionary<string,string>{
        {"whatsapp","WhatsApp"},
        {"teams","Teams"},{"chrome","Chrome"},{"youtube","YouTube"},{"ytmusic","YouTube Music"},
        {"netflix","Netflix"},{"twitch","Twitch"},{"primevideo","Prime Video"},{"discord","Discord"},{"spotify","Spotify"},
        {"brotato","Brotato"},{"fortnite","Fortnite"},{"counterstrike","Counter-Strike"},{"callofduty","Call of Duty"}
    };
    const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static readonly Regex BrowserEnd=new Regex(@"\s+[-–—|·]\s+(?:google chrome|microsoft (?:edge|edge beta)|mozilla firefox|firefox|opera(?: gx)?|vivaldi|brave|chromium|arc)(?:\s+[\(\[].*?[\)\]])?$",Options);
    static readonly Regex SiteEnd=new Regex(@"(?:^|\s+[-–—|·]\s+)(?:\(\d+\+?\)\s*)?(youtube music|youtube|twitch|netflix|spotify(?: web player)?|discord|whatsapp(?: web)?|microsoft teams|(?:amazon )?prime video)$",Options);
    static readonly Regex ProfileSuffix=new Regex(@"\s+[-–—|·]\s+(?:(?:profil(?:e)?|person)\s+\d+|arbeit|privat|persönlich|personal|work|inkognito|incognito|inprivate)$",Options);
    // Match game executables, not arbitrary tab titles, other games' launchers or shared anti-cheat tools.
    static readonly Regex FortniteClient=new Regex(@"^fortniteclient-win64-shipping(?:[_-](?:eac(?:_eos)?|be|eos|eac_eos_shipping))$",Options);
    static readonly Regex CodClient=new Regex(@"^cod(?:2[0-9](?:-cod)?(?:_(?:sp|mp|retail|win64_shipping))?|(?:sp|mp)|_(?:sp|mp|hq|retail))$",Options);
    public static string Recognize(string process, string title) {
        string p=(process??"").ToLowerInvariant();
        if(p.EndsWith(".exe",StringComparison.Ordinal))p=p.Substring(0,p.Length-4);
        string brand;
        if(Brands.TryGetValue(p,out brand))return brand;
        if(FortniteClient.IsMatch(p))return "fortnite";
        if(CodClient.IsMatch(p))return "callofduty";
        if(!Browsers.Contains(p))return "";
        string t=BrowserEnd.Replace((title??"").Trim(),"");
        t=ProfileSuffix.Replace(t,"").Trim();
        t=Regex.Replace(t,@"^\(\d+\+?\)\s*","");
        Match m=SiteEnd.Match(t);
        if(m.Success) {
            switch(m.Groups[1].Value.ToLowerInvariant()) {
                case "whatsapp web": return "whatsapp";
                case "youtube music": return "ytmusic";
                case "microsoft teams": return "teams";
                case "amazon prime video": case "prime video": return "primevideo";
                case "spotify web player": return "spotify";
                default: return m.Groups[1].Value.ToLowerInvariant();
            }
        }
        if(Regex.IsMatch(t,@"^discord\s+\|\s+",Options)) return "discord";
        if(Regex.IsMatch(t,@"^(?:amazon )?prime video\s*:\s+",Options)) return "primevideo";
        if(Regex.IsMatch(t,@"^spotify\s+[-–—]\s+web player\b",Options)) return "spotify";
        return p=="chrome"?"chrome":"";
    }

    // One immutable PNG buffer per known logo. The FPS panel can reuse it too.
    static readonly Dictionary<string,byte[]> marks=new Dictionary<string,byte[]>(StringComparer.Ordinal);
    internal static void ResetLogos(){lock(marks)marks.Clear();}
    public static byte[] IconBytes(string brand) {
        if (String.IsNullOrEmpty(brand) ||
            !(Labels.ContainsKey(brand) || brand=="volume" || brand=="winspeaker" || brand=="browser" || brand=="chatgpt"))
            return null;
        lock(marks) {
            byte[] data;
            if(marks.TryGetValue(brand,out data))return data;
            try { data=StoreProfile.Graphic("apps/"+brand+".png"); }
            catch(IOException) { data=null; }
            catch(UnauthorizedAccessException) { data=null; }
            marks.Add(brand,data);
            return data;
        }
    }

    sealed class Artwork {
        internal readonly string Label;
        internal readonly byte[] IconData;
        internal Artwork(string name,byte[] image) { Label=name; IconData=image; }
    }

    static readonly Dictionary<string,Artwork> cache=new Dictionary<string,Artwork>(StringComparer.OrdinalIgnoreCase);
    static Artwork Native(string path,string process) {
        Artwork saved;
        if(!String.IsNullOrEmpty(path) && cache.TryGetValue(path,out saved))return saved;
        string label=process.Length==0?"Windows":process;
        byte[] image=IconBytes(Browsers.Contains(process)?"browser":"volume");
        if(path.Length>3 && path[1]==':' && new DriveInfo(path.Substring(0,1)).DriveType==DriveType.Fixed) {
            try {
                string name=FileVersionInfo.GetVersionInfo(path).FileDescription;
                if(!String.IsNullOrWhiteSpace(name))label=name.Trim();
            } catch(Exception) {}
            try {
                using(Icon icon=Icon.ExtractAssociatedIcon(path))
                using(Bitmap bmp=icon.ToBitmap())
                using(var data=new MemoryStream()) {
                    bmp.Save(data,ImageFormat.Png);
                    image=data.ToArray();
                }
            } catch(Exception) {}
        }
        switch(process) {
            case "explorer": label="Explorer";break;
            case "streamdeck": label="Stream Deck";break;
            case "msedge": label="Edge";break;
            case "firefox": label="Firefox";break;
        }
        if(cache.Count>=80)cache.Clear();
        var result=new Artwork(label,image);
        if(!String.IsNullOrEmpty(path))cache[path]=result;
        return result;
    }
    // Both desktop launchers belong to the same signed Store package. Never
    // identify Codex from the title of a browser, a document or a console.
    public static string CodexPackage(string path) {
        if(String.IsNullOrEmpty(path))return "";
        string apps=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps")+@"\";
        if(!path.StartsWith(apps,StringComparison.OrdinalIgnoreCase))return "";
        Match m=Regex.Match(path.Substring(apps.Length),
            @"^(OpenAI\.Codex_[0-9]+(?:\.[0-9]+){3}_(?:x64|arm64)__2p2nqsd0c76g0)\\app\\(?:ChatGPT|Codex)\.exe$",Options);
        return m.Success ? m.Groups[1].Value : "";
    }
    // On a dial press, a running Discord may have hidden its main Electron
    // window in the tray. Launching Discord.exe again can leave it there.
    delegate bool VisitWindow(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(VisitWindow visit,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd,StringBuilder name,int size);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint kind);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct Placement {
        public int size,flags,cmd,minX,minY,maxX,maxY,left,top,right,bottom;
    }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd,ref Placement bounds);
    static readonly string discordFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Discord");
    internal static bool DiscordClient(string path) {
        if(String.IsNullOrEmpty(path) || !path.StartsWith(discordFolder+@"\",StringComparison.OrdinalIgnoreCase))return false;
        return Regex.IsMatch(path.Substring(discordFolder.Length+1),@"^app-[0-9]+(?:\.[0-9]+){1,4}\\Discord\.exe\z",Options);
    }
    internal static bool MainChatWindow(int style,int extra,int width,int height) {
        // Exclude child, tool, overlay, non-activating and small helper windows.
        return (style&0x40000000)==0 && (extra&0x08000080)==0 && (style&0x40000)!=0 &&
            width>=460 && height>=300;
    }
    internal static IntPtr DiscordWindow() {
        IntPtr best=IntPtr.Zero;
        long score=0;
        var cls=new StringBuilder(64);
        EnumWindows(delegate(IntPtr h,IntPtr unused) {
            if(GetWindow(h,4)!=IntPtr.Zero || GetClassName(h,cls,cls.Capacity)==0 ||
               cls.ToString()!="Chrome_WidgetWin_1")return true;
            Placement bounds=new Placement {size=Marshal.SizeOf(typeof(Placement))};
            if(!GetWindowPlacement(h,ref bounds))return true;
            int width=bounds.right-bounds.left,height=bounds.bottom-bounds.top;
            if(!MainChatWindow(GetWindowLong(h,-16),GetWindowLong(h,-20),width,height))return true;
            int pid;
            GetWindowThreadProcessId(h,out pid);
            if(pid<=0 || !DiscordClient(Exe(pid)))return true;
            long rank=(long)width*height+(IsWindowVisible(h)?(1L<<40):0);
            if(rank>score){best=h;score=rank;}
            return true;
        },IntPtr.Zero);
        return best;
    }
    internal static bool RestoreDiscord() {
        IntPtr h=DiscordWindow();
        if(h==IntPtr.Zero)return false;
        int pid;
        GetWindowThreadProcessId(h,out pid);
        if(!DiscordClient(Exe(pid)))return false;
        bool minimized=IsIconic(h), hidden=!IsWindowVisible(h);
        // Restore a minimized window. SW_SHOW also preserves maximized state.
        if((minimized || hidden) && !ShowWindowAsync(h,minimized?9:5))return false;
        SetForegroundWindow(h);
        return true;
    }
    internal IntPtr FocusHandle {get{return handle;}}
    internal int Pid { get; private set; }
    internal string ProcessName { get; private set; }
    internal string Package { get; private set; }
    internal string Label { get; private set; }
    internal byte[] IconData { get; private set; }
    IntPtr handle;
    string fullPath = "";
    readonly Stopwatch age = new Stopwatch();
    internal void Invalidate() { age.Reset();lock(cache)cache.Clear(); }
    internal bool IsCurrent() {
        int now;
        return handle!=IntPtr.Zero && handle==GetForegroundWindow()
            && GetWindowThreadProcessId(handle,out now)!=0 && now==Pid && Pid>0;
    }
    internal void Capture() {
        int pid=0;
        IntPtr window=GetForegroundWindow();
        if(window!=IntPtr.Zero)GetWindowThreadProcessId(window,out pid);
        bool changed=pid!=Pid || window!=handle || !age.IsRunning || age.ElapsedMilliseconds>=5000;
        if(changed) {
            Pid=pid;
            handle=window;
            fullPath=pid>0 ? Exe(pid):"";
            ProcessName=Path.GetFileNameWithoutExtension(fullPath).ToLowerInvariant();
            if(ProcessName.Length==0 && pid>0) {
                try { using(var p=Process.GetProcessById(pid))ProcessName=p.ProcessName.ToLowerInvariant(); }
                catch(Exception) {}
            }
            Package=(ProcessName=="chatgpt" || ProcessName=="codex")?CodexPackage(fullPath):"";
            age.Restart();
        }
        if(!changed && !Browsers.Contains(ProcessName))return;
        string label;byte[] image;
        GetArtwork(window,ProcessName,fullPath,out label,out image);
        Label=label;
        IconData=image;
    }

    internal static void GetArtwork(IntPtr hwnd,string processName,string executablePath,
        out string label,out byte[] icon) {
        string process=(processName??"").ToLowerInvariant();
        if(process.EndsWith(".exe",StringComparison.Ordinal))process=process.Substring(0,process.Length-4);
        string title="";
        if(hwnd!=IntPtr.Zero && Browsers.Contains(process)) {
            // Most tab titles fit in 256 characters. Retry longer titles to
            // preserve the site suffix without retaining any title in a cache.
            var text=new StringBuilder(256);
            if(GetWindowText(hwnd,text,text.Capacity)==text.Capacity-1){
                text=new StringBuilder(2048);
                GetWindowText(hwnd,text,text.Capacity);
            }
            title=text.ToString();
        }
        string brand=Recognize(process,title);
        if(brand.Length>0) {
            label=Labels[brand];
            icon=IconBytes(brand);
        } else {
            Artwork native;
            lock(cache)native=Native(executablePath??"",process);
            label=(process=="chatgpt" || process=="codex") && CodexPackage(executablePath)!="" ? "Codex":native.Label;
            icon=native.IconData;
        }
    }
}
}
