using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
namespace DeckControl {
// Only an already-running Outlook instance is queried. Do not retain Office
// objects between requests, enumerate mail, select items or initiate logon.
public static class InboxKey {
    const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

    static object Invoke(object obj, string method, params object[] args) {
        return obj.GetType().InvokeMember(method,PublicInstance|BindingFlags.InvokeMethod,
            null,obj,args,CultureInfo.InvariantCulture);
    }
    static void Release(object obj) {
        try { if(obj!=null && Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj); } catch {}
    }
    public static int Unread() {
        object app=null, ns=null, folder=null;
        try {
            app=Marshal.GetActiveObject("Outlook.Application");
            ns=Invoke(app,"GetNamespace","MAPI");
            folder=Invoke(ns,"GetDefaultFolder",6); // olFolderInbox
            object n=folder.GetType().InvokeMember("UnReadItemCount",PublicInstance|BindingFlags.GetProperty,
                null,folder,null,CultureInfo.InvariantCulture);
            return n is int && (int)n>=0 ? (int)n : -1;
        } catch { return -1; }
        finally { Release(folder);Release(ns);Release(app); }
    }
}
// Use the UI Automation client supplied with .NET Framework. Resolve it only
// when needed so unavailable accessibility services do not affect audio or mail.
internal static class RailAutomation {
    const string AssemblySuffix=", Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35";
    const string Namespace="System.Windows.Automation.";
    static readonly Lazy<Bridge> source=new Lazy<Bridge>(()=>new Bridge());
    sealed class Node {
        internal object element;
        internal RectangleF bounds;
        internal string role;
    }
    sealed class Bridge {
        readonly Type element,request;
        readonly MethodInfo fromHandle,children,cached,current,activate,add;
        readonly object scope,filter,condition,bounds,role,name,id,help,status,aria;
        readonly PropertyInfo treeFilter;
        object Field(string key) {
            var field=element.GetField(key+"Property");
            return field==null?null:field.GetValue(null);
        }
        internal Bridge(){
            var client=Assembly.Load("UIAutomationClient"+AssemblySuffix);
            var types=Assembly.Load("UIAutomationTypes"+AssemblySuffix);
            element=client.GetType(Namespace+"AutomationElement",true);
            request=client.GetType(Namespace+"CacheRequest",true);
            Type property=types.GetType(Namespace+"AutomationProperty",true);
            fromHandle=element.GetMethod("FromHandle",new[]{typeof(IntPtr)});
            children=element.GetMethod("FindAll");
            current=element.GetMethod("GetCurrentPropertyValue",new[]{property});
            cached=element.GetMethod("GetCachedPropertyValue",new[]{property});
            activate=request.GetMethod("Activate");
            add=request.GetMethod("Add",new[]{property});
            treeFilter=request.GetProperty("TreeFilter");
            filter=client.GetType(Namespace+"Automation",true).GetField("RawViewCondition").GetValue(null);
            condition=client.GetType(Namespace+"Condition",true).GetField("TrueCondition").GetValue(null);
            scope=Enum.Parse(types.GetType(Namespace+"TreeScope",true),"Children");
            bounds=Field("BoundingRectangle");role=Field("ControlType");
            name=Field("Name");id=Field("AutomationId");help=Field("HelpText");status=Field("ItemStatus");
            aria=Field("AriaRole");
            if(fromHandle==null||children==null||current==null||cached==null||activate==null||add==null||
                treeFilter==null||bounds==null||role==null||name==null)throw new MissingMemberException();
        }
        Node Wrap(object el,MethodInfo get) {
            var result=new Node{element=el,role=""};
            var b=get.Invoke(el,new[]{bounds});
            if(b!=null && !(bool)b.GetType().GetProperty("IsEmpty").GetValue(b,null)){
                var t=b.GetType();
                result.bounds=new RectangleF((float)(double)t.GetProperty("X").GetValue(b,null),
                    (float)(double)t.GetProperty("Y").GetValue(b,null),
                    (float)(double)t.GetProperty("Width").GetValue(b,null),
                    (float)(double)t.GetProperty("Height").GetValue(b,null));
            }
            var c=get.Invoke(el,new[]{role});
            if(c!=null){
                var full=c.GetType().GetProperty("ProgrammaticName").GetValue(c,null) as string;
                if(!String.IsNullOrEmpty(full))result.role=full.Substring(full.LastIndexOf('.')+1);
            }
            return result;
        }
        internal object Root(IntPtr hwnd){
            var el=fromHandle.Invoke(null,new object[]{hwnd});
            return el==null?null:Wrap(el,current);
        }
        internal List<object> Children(Node n){
            var result=new List<object>();
            var r=Activator.CreateInstance(request);
            treeFilter.SetValue(r,filter,null);
            // Batch geometry and roles only. No chat, window or contact labels.
            add.Invoke(r,new[]{bounds});add.Invoke(r,new[]{role});
            IEnumerable items;
            using((IDisposable)activate.Invoke(r,null)){
                items=(IEnumerable)children.Invoke(n.element,new[]{scope,condition});
            }
            foreach(var item in items) {
                if(result.Count>=128)break;
                var child=Wrap(item,cached);
                result.Add(child);
            }
            return result;
        }
        internal List<object> Sliders(Node root){
            var client=element.Assembly;
            var types=role.GetType().Assembly;
            object slider=types.GetType(Namespace+"ControlType",true).GetField("Slider").GetValue(null);
            object descendants=Enum.Parse(scope.GetType(),"Descendants");
            object test=Activator.CreateInstance(client.GetType(Namespace+"PropertyCondition",true),new object[]{role,slider});
            var items=(IEnumerable)children.Invoke(root.element,new[]{descendants,test});
            var result=new List<object>();
            foreach(var item in items){if(result.Count==10)break;result.Add(Wrap(item,current));}
            return result;
        }
        internal object Range(Node slider){
            var range=element.Assembly.GetType(Namespace+"RangeValuePattern",true).GetField("Pattern").GetValue(null);
            return element.GetMethod("GetCurrentPattern").Invoke(slider.element,new[]{range});
        }
        internal RectangleF VolumeBar(Node n){
            // Spotify exposes a hidden, 10%-step input inside a single pixel
            // wrapper. Its immediate outer group is the real continuous bar.
            var type=element.Assembly.GetType(Namespace+"TreeWalker");
            var walker=type.GetField("RawViewWalker").GetValue(null);
            var parent=type.GetMethod("GetParent",new[]{element});
            object el=n.element;
            var chain=new Node[3];
            for(int i=0;i<chain.Length;i++){
                el=parent.Invoke(walker,new[]{el});
                if(el==null)return RectangleF.Empty;
                chain[i]=Wrap(el,current);
                if(chain[i].role!="Group")return RectangleF.Empty;
            }
            return SpotifySlider.ResolveBar(chain[0].bounds,chain[1].bounds,chain[2].bounds);
        }
        internal string Text(Node n,string key){
            object p=key=="name"?name:key=="id"?id:key=="help"?help:key=="status"?status:aria;
            return p==null?"":current.Invoke(n.element,new[]{p}) as string??"";
        }
    }
    internal static void VerifyFramework(){var bridge=source.Value;}
    internal static object Root(IntPtr hwnd) {
        if(hwnd==IntPtr.Zero)return null;
        try {return source.Value.Root(hwnd);}catch{return null;}
    }
    internal static List<object> Children(object node){
        try {if(node is Node)return source.Value.Children((Node)node);}catch{}
        return new List<object>();
    }
    internal static RectangleF Bounds(object n){return n is Node?((Node)n).bounds:RectangleF.Empty;}
    internal static string Role(object n){return n is Node?((Node)n).role:"";}
    static string Read(object n,string key){
        try {if(n is Node)return source.Value.Text((Node)n,key);}catch{}
        return "";
    }
    internal static string Name(object n){return Read(n,"name");}
    internal static string AutomationId(object n){return Read(n,"id");}
    internal static string Status(object n){return Read(n,"status");}
    internal static string Help(object n){return Read(n,"help");}
    internal static string AriaRole(object n){return Read(n,"aria");}
    internal static List<object> Sliders(object n){return source.Value.Sliders((Node)n);}
    internal static object Range(object n){return source.Value.Range((Node)n);}
    internal static RectangleF VolumeBar(object n){return source.Value.VolumeBar((Node)n);}
}
internal static class TeamsBadge {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string kind,string title);
    const RegexOptions Opt=RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    static readonly Regex ButtonId=new Regex(
        @"^(?:AppId:\s*)?(?:MSTeams_8wekyb3d8bbwe!MSTeams|Microsoft\.Teams|com\.squirrel\.Teams\.Teams)\s*$",Opt);
    static readonly Regex Count=new Regex(
        @"(?<![\w+])([1-9]\d{0,3}\+?|0)\s+(?:(?:neue\w*|ungelesene\w*|new|unread)\s+)*(?:elemente?|items?|benachrichtigungen?|benachrichtigung|mitteilungen?|mitteilung|nachrichten?|nachricht|notifications?|messages?|chats?|hinweise?)\b",Opt);
    internal static bool MatchId(string id) {
        return !String.IsNullOrEmpty(id) && ButtonId.IsMatch(id);
    }
    internal static string Parse(string detail) {
        string clean=(detail??"").Replace("\u200e","").Replace("\u200f","").Trim();
        if(Regex.IsMatch(clean,@"^(?:[1-9]\d{0,3}\+?|0)\z"))return clean;
        var match=Count.Match(clean);
        return match.Success?match.Groups[1].Value:null;
    }
    static object Find(object root,int depth,ref int budget) {
        if(root==null || depth>12 || budget<=0)return null;
        foreach(var n in RailAutomation.Children(root)){
            if(--budget<0)break;
            string role=RailAutomation.Role(n);
            if(role=="Button"||role=="ListItem"||role=="MenuItem"||role=="Custom"){
                if(MatchId(RailAutomation.AutomationId(n)))return n;
                if(role!="Custom")continue;
            }
            if(role=="Text"||role=="Image"||role=="Edit"||role=="Window")continue;
            var found=Find(n,depth+1,ref budget);
            if(found!=null)return found;
        }
        return null;
    }
    // Called by the one badge reader. Keep only the matching button. Check
    // its live automation ID on every poll and rediscover it after a taskbar
    // rebuild, a recycled element or a short absolute lifetime.
    static object cachedButton;
    static IntPtr cachedTaskbar;
    static long refreshAt;
    static object Button(IntPtr h,long now){
        if(cachedButton!=null && cachedTaskbar==h && now<refreshAt &&
            MatchId(RailAutomation.AutomationId(cachedButton)))return cachedButton;
        cachedButton=null;
        if(h==IntPtr.Zero)return null;
        int budget=320;
        cachedButton=Find(RailAutomation.Root(h),0,ref budget);
        cachedTaskbar=h;
        refreshAt=now+20*Stopwatch.Frequency;
        return cachedButton;
    }
    static string ReadTaskbar(){
        IntPtr h=FindWindow("Shell_TrayWnd",null);
        var button=Button(h,Stopwatch.GetTimestamp());
        if(button==null)return Report("Teams button unavailable",null);
        // Here Explorer exposes "2 Elemente" in HelpText. A plain Teams
        // button without a badge has neither a count nor a red bubble.
        string number=Parse(RailAutomation.Help(button))??Parse(RailAutomation.Status(button));
        if(number==null) {
            foreach(var child in RailAutomation.Children(button)){
                string role=RailAutomation.Role(child);
                if(role!="Text" && role!="Image")continue;
                number=Parse(RailAutomation.Name(child));
                if(number!=null)break;
            }
        }
        return Report("Teams taskbar accessible",number??"0");
    }
    internal static string Read(){
        try{
            RailAutomation.VerifyFramework();
            return ReadTaskbar();
        }catch(Exception ex){return Report("Taskbar unavailable "+ex.GetType().Name,null);}
    }
    // Main Teams window selection is used separately by the presence icons.
    delegate bool Visit(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit,IntPtr data);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd,int index);
    [StructLayout(LayoutKind.Sequential)] struct Placement {
        public int size,flags,cmd,minX,minY,maxX,maxY,left,top,right,bottom;
    }
    [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd,ref Placement placement);
    static string Report(string state,string result){return result;}
    internal static long Score(int style,int extra,int width,int height,bool minimized){
        if((style&0x40000000)!=0 || (extra&0x08000080)!=0 || width<250 || height<180)return -1;
        return (long)width*height+(minimized?0:(1L<<40))+((style&0x40000)==0?0:(1L<<42));
    }
    internal static IEnumerable<IntPtr> Windows(){
        int session;
        using(var current=Process.GetCurrentProcess())session=current.SessionId;
        var ids=new HashSet<int>();
        // GetProcessesByName enumerates the system for each alias on .NET
        // Framework. Filter a single snapshot before checking session IDs.
        var apps=Process.GetProcesses();
        try{
            foreach(var app in apps)try{
                string name=app.ProcessName;
                if((name.Equals("ms-teams",StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("teams",StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("msteams",StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("teams2",StringComparison.OrdinalIgnoreCase)) && app.SessionId==session)
                    ids.Add(app.Id);
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }finally{foreach(var app in apps)app.Dispose();}
        if(ids.Count==0)yield break;
        // The first window owned by Teams may be a notification, a call popup
        // or a helper. Rank actual application windows, using restore bounds
        // for minimized windows. No window captions or account data are read.
        var windows=new List<KeyValuePair<long,IntPtr>>();
        EnumWindows(delegate(IntPtr hwnd,IntPtr unused){
            int pid;GetWindowThreadProcessId(hwnd,out pid);
            if(!ids.Contains(pid) || !IsWindowVisible(hwnd))return true;
            Placement p=new Placement{size=Marshal.SizeOf(typeof(Placement))};
            if(!GetWindowPlacement(hwnd,ref p))return true;
            long score=Score(GetWindowLong(hwnd,-16),GetWindowLong(hwnd,-20),p.right-p.left,p.bottom-p.top,IsIconic(hwnd));
            if(score>=0)windows.Add(new KeyValuePair<long,IntPtr>(score,hwnd));
            return true;
        },IntPtr.Zero);
        windows.Sort((a,b)=>b.Key.CompareTo(a.Key));
        foreach(var w in windows)yield return w.Value;
    }
}
}
