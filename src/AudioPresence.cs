using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// Read the user's own presence control on a background worker.
namespace DeckControl {
internal static class ChatPresence {
    const RegexOptions Opt=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static readonly Regex Account=new Regex(@"\b(kontomanager|kontoverwaltung|konto verwalten|profil(?:bild|manager|menü)?|profil und status|konten und organisationen|benutzerkonto|account manager|manage account|manage profile|profile|avatar|your status|dein status|status festlegen|set status|user settings|benutzereinstellungen|benutzerprofil)\b",Opt);
    static readonly Regex OwnArea=new Regex(@"^(?:benutzer(?:bereich|status und [\w-]*einstellungen)|nutzer(?:bereich|status und einstellungen)|user (?:area|status and settings|settings)|dein (?:profil|benutzerbereich)|your profile|status und einstellungen)[\s.,:]*$",Opt);
    static readonly Regex AccountId=new Regex(@"(?:^|[-_])(?:me-control|mecontrol|account-manager|profile-button|profilepicture|current-user|user-area|user-panel|profile-avatar|user-settings|my-status)(?:$|[-_])",Opt);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    internal static string Parse(string value) {
        if(String.IsNullOrWhiteSpace(value))return "";
        string s=value.Replace('\u00a0',' ').Replace('\u200e',' ').Replace('\u200f',' ').Trim();
        if(Regex.IsMatch(s,@"\b(?:nicht verfügbar|offline|unsichtbar|invisible|appear offline|als offline anzeigen|nicht angemeldet|unavailable)\b",Opt))return "offline";
        if(Regex.IsMatch(s,@"\b(?:bitte nicht stören|nicht stören|do not disturb|dnd|fokussiert|focusing|presenting|präsentiert|präsentation)\b",Opt))return "dnd";
        if(Regex.IsMatch(s,@"\b(?:beschäftigt|busy|im gespräch|in einem (?:gespräch|anruf|meeting)|in einer besprechung|in a (?:call|meeting)|on a call|telefoniert)\b",Opt))return "busy";
        if(Regex.IsMatch(s,@"\b(?:abwesend|bin gleich zurück|gleich zurück|away|idle|be right back|inaktiv|abwesenheit|außer haus|out of office)\b",Opt))return "away";
        if(Regex.IsMatch(s,@"\b(?:streaming|streamt gerade)\b",Opt))return "stream";
        if(Regex.IsMatch(s,@"\b(?:online|verfügbar|available)\b",Opt))return "online";
        return "";
    }
    sealed class Search {
        internal readonly bool discord;
        internal readonly RectangleF bounds;
        readonly double scale;
        internal readonly bool minimized;
        internal int visited;
        internal object hit;
        internal readonly Stopwatch watch=Stopwatch.StartNew();
        internal Search(bool d,IntPtr hwnd,RectangleF b) {
            discord=d;bounds=b;scale=Math.Max(1,GetDpiForWindow(hwnd)/96.0);minimized=IsIconic(hwnd);
        }
        internal string Find(object parent,int depth,bool owner) {
            if(depth>38 || visited>=320 || watch.ElapsedMilliseconds>3500)return "";
            var containers=new List<KeyValuePair<object,bool>>();
            foreach(var node in RailAutomation.Children(parent)){
                if(++visited>320 || watch.ElapsedMilliseconds>3500)break;
                string role=RailAutomation.Role(node);
                if(Regex.IsMatch(role,@"^(Edit|List|ListItem|Tree|TreeItem|Table|DataGrid|DataItem|TabItem|ScrollBar|Menu|Hyperlink|MenuItem)$"))continue;
                RectangleF b=RailAutomation.Bounds(node);
                double w=b.Width/scale,h=b.Height/scale;
                if(!owner && !minimized && !b.IsEmpty) {
                    if(discord) {
                        if((b.Left-bounds.Left)/scale>345 || (bounds.Bottom-b.Bottom)/scale>102)continue;
                    } else if((bounds.Right-b.Right)/scale>350 || (b.Top-bounds.Top)/scale>84)continue;
                }
                bool button=role=="Button" || role=="SplitButton";
                bool detail=role=="Image" || role=="Text";
                bool region=role=="Group" || role=="Pane" || role=="Custom";
                bool specific=!minimized && !b.IsEmpty && w>=9 && w<=(discord?480:260) && h>=9 && h<=(discord?104:80);
                bool here=owner;
                if((button || region || role=="Image") && !owner && (specific || minimized)){
                    
                    string id=RailAutomation.AutomationId(node);
                    bool exact=AccountId.IsMatch(id);
                    if(exact || specific && (button || (discord && region) || role=="Image")){
                        string name=RailAutomation.Name(node);
                        here=exact || (discord && OwnArea.IsMatch(name.Trim())) || (button && Account.IsMatch(name));
                        
                    }
                }
                if(here && (button || region || detail)){
                    string status=ReadControl(node);
                    if(status!=""){hit=node;return status;}
                }
                if(!detail && (!button || here))containers.Add(new KeyValuePair<object,bool>(node,here));
            }
            foreach(var c in containers){
                string result=Find(c.Key,depth+1,c.Value);
                if(result!="")return result;
            }
            return "";
        }
    }
    static string ReadControl(object node){
        string state=Parse(RailAutomation.Status(node));
        if(state=="")state=Parse(RailAutomation.Name(node));
        if(state=="")state=Parse(RailAutomation.Help(node));
        return state;
    }
    sealed class Source {
        readonly bool discord;
        readonly object gate=new object();
        string value="";
        long next;
        bool busy,discard;
        IntPtr window;
        object control;
        internal Source(bool d){discord=d;}
        string Read(){
            IntPtr hwnd=IntPtr.Zero;
            if(discord)hwnd=AudioWindow.DiscordWindow();
            else foreach(var h in TeamsBadge.Windows()){hwnd=h;break;}
            if(hwnd==IntPtr.Zero || !IsWindowVisible(hwnd)){control=null;return "";}
            if(control!=null && window==hwnd) {
                string status=ReadControl(control);
                if(status!="")return status;
            }
            control=null;
            var root=RailAutomation.Root(hwnd);
            if(root==null)return "";
            var search=new Search(discord,hwnd,RailAutomation.Bounds(root));
            string result=search.Find(root,0,false);
            if(result!=""){control=search.hit;window=hwnd;}
            return result;
        }
        void Update(object unused){
            string result;
            try { result=Read(); }catch(Exception){result="";control=null;}
            lock(gate){
                if(discard)control=null;
                else {
                    value=result;
                    next=Stopwatch.GetTimestamp()+(value==""?12:4)*Stopwatch.Frequency;
                }
                busy=false;
            }
        }
        internal string Poll(bool closed){
            // Never hold the gate during UI Automation. A late reply after
            // closing the app or suspending the deck must not restore a badge.
            lock(gate){
                if(closed){
                    value="";next=0;discard=true;
                    if(!busy)control=null;
                }else if(!busy && Stopwatch.GetTimestamp()>=next){
                    discard=false;
                    busy=System.Threading.ThreadPool.QueueUserWorkItem(Update);
                }
                return value;
            }
        }
    }
    static readonly Source ms=new Source(false),dc=new Source(true);
    internal static string Read(bool discord,bool closed) {
        return (discord?dc:ms).Poll(closed);
    }
}
}
