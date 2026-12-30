using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows;

namespace DeckControl {
    internal sealed class MeetingUia : IDisposable {
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access,bool inherit,int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder name,ref int length);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackageFamilyName(IntPtr process,ref uint length,StringBuilder name);

        readonly bool discord;
        readonly AutomationPropertyChangedEventHandler handler;
        readonly Stopwatch age=new Stopwatch();
        readonly List<AutomationElement> watched=new List<AutomationElement>();
        readonly Condition filter;
        sealed class Pair {
            internal IntPtr Window;
            internal int Pid;
            internal AutomationElement Root,Mic,Share,User,Disconnect;
        }
        Pair active;
        internal MeetingUia(bool discord,Action signal){
            this.discord=discord;
            handler=(o,e)=>signal();
            var button=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button);
            if(discord)filter=new OrCondition(button,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.CheckBox));
            else filter=new AndCondition(button,new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty,"microphone-button"),
                new PropertyCondition(AutomationElement.AutomationIdProperty,"share-button")));
        }
        bool Verified(IntPtr window,int expected){
            int pid;
            if(window==IntPtr.Zero||!IsWindowVisible(window)||GetWindowThreadProcessId(window,out pid)==0||pid<=0||pid!=expected)return false;
            var h=OpenProcess(0x1000,false,pid);
            if(h==IntPtr.Zero)return false;
            try{
                var text=new StringBuilder(2048);int n=text.Capacity;
                if(!QueryFullProcessImageName(h,0,text,ref n))return false;
                string exe=text.ToString();
                if(discord)return AudioWindow.DiscordClient(exe);
                if(!String.Equals(Path.GetFileName(exe),"ms-teams.exe",StringComparison.OrdinalIgnoreCase))return false;
                uint len=(uint)text.Capacity;text.Length=0;
                return GetPackageFamilyName(h,ref len,text)==0&&
                    String.Equals(text.ToString(),"MSTeams_8wekyb3d8bbwe",StringComparison.OrdinalIgnoreCase);
            }finally{CloseHandle(h);}
        }
        static bool ValidId(string id){return id=="microphone-button"||id=="share-button";}
        static string Runtime(AutomationElement item){
            int[] id=item.GetRuntimeId();
            if(id==null||id.Length==0)throw new InvalidOperationException();
            return String.Join(".",id);
        }
        static bool Panel(Rect root,Rect rect,double scale,bool mic){
            return !root.IsEmpty&&!rect.IsEmpty&&root.Contains(rect)&&
                MeetingLabels.InPanel((rect.Left-root.Left)/scale,(root.Bottom-rect.Bottom)/scale,rect.Width/scale,rect.Height/scale,mic);
        }
        static bool IsMic(MeetingAction a){return a==MeetingAction.Mute||a==MeetingAction.Unmute;}
        static bool IsShare(MeetingAction a){return a==MeetingAction.Choose||a==MeetingAction.Stop;}
        MeetingAction Button(AutomationElement item,Rect root,double scale){
            if(item==null)return MeetingAction.None;
            var type=item.Current.ControlType;
            if(type!=ControlType.Button&&!(discord&&type==ControlType.CheckBox))return MeetingAction.None;
            Rect b=item.Current.BoundingRectangle;
            if(discord&&!Panel(root,b,scale,false))return MeetingAction.None;
            string id=discord?"":item.Current.AutomationId;
            if(!discord&&!ValidId(id))return MeetingAction.None;
            var action=MeetingLabels.Classify(discord,id,item.Current.Name);
            if(discord&&(IsMic(action)||action==MeetingAction.Personal)&&!Panel(root,b,scale,true))return MeetingAction.None;
            return action;
        }
        Pair Locate(IntPtr hwnd){
            int pid;
            if(GetWindowThreadProcessId(hwnd,out pid)==0||!Verified(hwnd,pid))return null;
            var root=AutomationElement.FromHandle(hwnd);
            if(root==null)return null;
            Rect bounds=root.Current.BoundingRectangle;
            double scale=Math.Max(1,GetDpiForWindow(hwnd)/96d);
            AutomationElementCollection items;
            // Do not request window titles, edit text, message or member names.
            // Cache geometry first, then inspect only local control candidates.
            var cache=new CacheRequest();
            cache.Add(AutomationElement.BoundingRectangleProperty);
            using(cache.Activate())items=root.FindAll(TreeScope.Descendants,filter);
            if(items.Count>420)throw new InvalidOperationException();
            var pair=new Pair{Window=hwnd,Pid=pid,Root=root};
            foreach(AutomationElement item in items){
                if(discord&&!Panel(bounds,item.Cached.BoundingRectangle,scale,false))continue;
                var kind=Button(item,bounds,scale);
                if(IsMic(kind)){
                    if(pair.Mic!=null)throw new InvalidOperationException();
                    pair.Mic=item;
                }else if(IsShare(kind)){
                    if(pair.Share!=null)throw new InvalidOperationException();
                    pair.Share=item;
                }else if(kind==MeetingAction.Personal)pair.User=item;
                else if(kind==MeetingAction.Disconnect)pair.Disconnect=item;
            }
            // Pre-join Teams audio controls lack the meeting's share button.
            // Discord requires a personal settings/deafen anchor; only its own
            // call strip with a Disconnect control can offer a share action.
            if(pair.Mic==null||(!discord&&pair.Share==null)||(discord&&pair.User==null))return null;
            if(discord&&pair.Disconnect==null)pair.Share=null;
            return pair;
        }
        Pair Discover(){
            if(discord)return Locate(AudioWindow.DiscordWindow());
            Pair selected=null;int count=0;
            foreach(var hwnd in TeamsBadge.Windows()){
                if(++count>6)return null;
                var pair=Locate(hwnd);
                if(pair==null)continue;
                if(selected!=null)return null;
                selected=pair;
            }
            return selected;
        }
        MeetingShot ReadPair(Pair pair){
            if(pair==null||!Verified(pair.Window,pair.Pid))return null;
            Rect bounds=pair.Root.Current.BoundingRectangle;
            double scale=Math.Max(1,GetDpiForWindow(pair.Window)/96d);
            var mic=Button(pair.Mic,bounds,scale);
            if(!IsMic(mic)||(discord&&Button(pair.User,bounds,scale)!=MeetingAction.Personal))return null;
            var share=Button(pair.Share,bounds,scale);
            if(!discord&&!IsShare(share))return null;
            if(discord&&pair.Share!=null&&(!IsShare(share)||Button(pair.Disconnect,bounds,scale)!=MeetingAction.Disconnect))return null;
            string host=pair.Pid+"/"+pair.Window.ToInt64()+"/"+Runtime(pair.Root);
            return new MeetingShot(host,pair.Mic.Current.IsEnabled?Runtime(pair.Mic):null,
                mic==MeetingAction.Unmute,
                IsShare(share)&&pair.Share.Current.IsEnabled?Runtime(pair.Share):null,
                IsShare(share)?(bool?)(share==MeetingAction.Stop):null);
        }
        void Subscribe(AutomationElement item){
            if(item==null)return;
            try{
                Automation.AddAutomationPropertyChangedEventHandler(item,TreeScope.Element,handler,
                    AutomationElement.NameProperty,AutomationElement.IsEnabledProperty);
                watched.Add(item);
            }catch{ /* periodic refresh remains active */ }
        }
        internal void Clear(){
            active=null;
            foreach(var item in watched)try{Automation.RemoveAutomationPropertyChangedEventHandler(item,handler);}catch{}
            watched.Clear();
        }
        internal MeetingShot Probe(){
            if(active!=null&&age.ElapsedMilliseconds<(active.Share==null?3300:9500)){
                var shot=ReadPair(active);
                if(shot!=null)return shot;
            }
            var found=Discover();
            var value=ReadPair(found);
            if(value==null){Clear();return null;}
            if(active==null||active.Pid!=found.Pid||active.Window!=found.Window||
                Runtime(active.Mic)!=Runtime(found.Mic)||
                (active.Share==null?"":Runtime(active.Share))!=(found.Share==null?"":Runtime(found.Share))){
                Clear();Subscribe(found.Mic);Subscribe(found.Share);
            }
            active=found;age.Restart();
            return value;
        }
        internal bool Invoke(MeetingShot request,bool share,Func<bool> allowed){
            if(!allowed())return false;
            var found=Discover();
            if(!request.Same(ReadPair(found),share)||!allowed())return false;
            var target=share?found.Share:found.Mic;
            object raw;
            if(!target.TryGetCurrentPattern(InvokePattern.Pattern,out raw))return false;
            var invoke=raw as InvokePattern;
            if(invoke==null||!request.Same(ReadPair(found),share)||
                !Verified(found.Window,found.Pid)||!allowed())return false;
            // One framework invocation only. Actual states come from the next
            // probe or a UIA event, never from the fact that Invoke returned.
            invoke.Invoke();
            return true;
        }
        public void Dispose(){Clear();}
    }
}
