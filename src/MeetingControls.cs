using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeckControl {
    internal enum MeetingAction { None, Mute, Unmute, Choose, Stop, Personal, Disconnect }

    // Only the local user's controls qualify. Button labels describe an action,
    // so "unmute" means muted. A missing label is never proof of unmuted.
    internal static class MeetingLabels {
        const RegexOptions Opt=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
        static readonly Regex Shortcuts=new Regex(
            @"\s*[,(]?\s*(?:ctrl|control|strg)\s*\+\s*(?:shift|umschalt)\s*\+\s*[a-z]\s*\)?\s*\z",Opt);
        static readonly Regex Spaces=new Regex(@"[\s\u200e\u200f]+",Opt);
        static readonly Regex On=new Regex(
            @"^(?:unmute(?: (?:your )?(?:mic|microphone))?|(?:mikrofon[- ]?)?stummschaltung(?: des mikrofons)? aufheben|mikrofon (?:wieder )?(?:aktivieren|einschalten))\z",Opt);
        static readonly Regex Off=new Regex(
            @"^(?:mute(?: (?:your )?(?:mic|microphone))?|(?:mikrofon )?stumm ?schalten|mikrofon (?:deaktivieren|ausschalten))\z",Opt);
        static readonly Regex Picker=new Regex(
            @"^(?:share (?:your )?(?:screen|window)|screen share|bildschirm (?:übertragen|teilen|freigeben)|bildschirmübertragung|bildschirmfreigabe)\z",Opt);
        static readonly Regex End=new Regex(
            @"^(?:stop (?:screen )?(?:sharing|streaming|presenting)|(?:teilen|freigabe|bildschirmfreigabe|bildschirmübertragung|übertragung|präsentation|präsentieren|stream) (?:beenden|stoppen))\z",Opt);
        static readonly Regex User=new Regex(
            @"^(?:user settings|benutzereinstellungen|deafen|undeafen|taub stellen|taubheit aufheben|ton (?:stummschalten|aktivieren|deaktivieren)|stumm schalten \(kopfhörer\))\z",Opt);
        static readonly Regex Disconnect=new Regex(
            @"^(?:disconnect|leave call|trennen|verbindung trennen|anruf (?:verlassen|beenden)|sprachkanal verlassen)\z",Opt);
        internal static MeetingAction Classify(bool discord,string id,string name){
            if(String.IsNullOrEmpty(name)||name.Length>140)return MeetingAction.None;
            string label=Shortcuts.Replace(Spaces.Replace(name," ").Trim(),"").Trim().TrimEnd('…','.').Trim();
            if(discord||id=="microphone-button"){
                if(On.IsMatch(label))return MeetingAction.Unmute;
                if(Off.IsMatch(label))return MeetingAction.Mute;
            }
            if(discord||id=="share-button"){
                if(End.IsMatch(label))return MeetingAction.Stop;
                if(Picker.IsMatch(label)||(!discord&&Regex.IsMatch(label,
                    @"^(?:share|share content|teilen|freigeben|inhalte? (?:teilen|freigeben))\z",Opt)))return MeetingAction.Choose;
            }
            if(discord){
                if(User.IsMatch(label))return MeetingAction.Personal;
                if(Disconnect.IsMatch(label))return MeetingAction.Disconnect;
            }
            return MeetingAction.None;
        }
        internal static bool InPanel(double x,double fromBottom,double w,double h,bool mic){
            return x>=0 && x<=360 && fromBottom>=0 && fromBottom<=(mic?104:310)
                && w>=8 && h>=8 && w<=176 && h<=102;
        }
    }

    // A snapshot contains no text, handles to accessible objects or chat data.
    internal sealed class MeetingShot {
        internal readonly string Host,Mic,Share;
        internal readonly bool? Muted,Sharing;
        internal MeetingShot(string host,string mic,bool? muted,string share,bool? sharing){
            Host=host;Mic=mic;Muted=muted;Share=share;Sharing=sharing;
        }
        internal bool Can(bool share){
            return share ? Share!=null && Sharing.HasValue : Mic!=null && Muted.HasValue;
        }
        internal bool Same(MeetingShot other,bool share){
            return other!=null&&Can(share)&&other.Can(share)&&Host==other.Host&&Mic==other.Mic&&
                (share ? Share==other.Share&&Sharing==other.Sharing : Muted==other.Muted);
        }
    }

    // One thread owns all UIA objects and subscriptions. No calls on the deck
    // loop, no synthetic keyboard input, no automatic "Go Live" confirmation.
    internal sealed class MeetingControls : IDisposable {
        readonly object gate=new object();
        readonly Func<bool> allowed;
        readonly bool discord;
        readonly Stopwatch time=Stopwatch.StartNew();
        readonly AutoResetEvent changed=new AutoResetEvent(false);
        volatile bool disposed;
        bool failed,executing,wantsShare;
        long pressed,received,unlock;
        MeetingShot current,queued;
        internal MeetingControls(bool discord,Func<bool> allowed){
            this.discord=discord;this.allowed=allowed;
            var thread=new Thread(Work){IsBackground=true,Name=discord?"DeckControl Discord controls":"DeckControl Teams controls"};
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        bool Enabled(){
            try{return !disposed&&allowed()&&!disposed;}catch{return false;}
        }
        void Signal(){
            if(!disposed)try{changed.Set();}catch(ObjectDisposedException){}
        }
        internal void Read(out bool? mute,out bool? sharing){
            lock(gate){
                var s=!disposed&&time.ElapsedMilliseconds-received<3100?current:null;
                mute=s==null?null:s.Muted;
                sharing=s==null?null:s.Sharing;
            }
        }
        internal bool Failed(){lock(gate){bool value=failed;failed=false;return value;}}
        internal bool Click(bool share){
            lock(gate){
                long now=time.ElapsedMilliseconds;
                if(disposed||current==null||!current.Can(share)||now-received>=3100||executing||queued!=null||now<unlock)return false;
                queued=current;pressed=now;wantsShare=share;
                Signal();return true;
            }
        }
        void Work(){
            try{
                using(var view=new MeetingUia(discord,Signal)){
                    while(!disposed){
                        MeetingShot request,s=null;
                        bool share;
                        lock(gate){request=queued;queued=null;executing=request!=null;share=wantsShare;}
                        bool ok=false;
                        try{
                            if(Enabled()){
                                if(request!=null){
                                    // Reject a queued press if the page, session, target or
                                    // current action changed before the final UIA call.
                                    ok=view.Invoke(request,share,()=>time.ElapsedMilliseconds-pressed<=1400&&Enabled());
                                }else s=view.Probe();
                            }else view.Clear();
                        }catch{view.Clear();}
                        lock(gate){
                            long now=time.ElapsedMilliseconds;
                            current=disposed?null:s;received=now;
                            if(request!=null){
                                executing=false;
                                if(!ok)failed=true;
                                unlock=now+(share?1400:450);
                            }
                        }
                        if(disposed)break;
                        int delay=request!=null?145:s==null?2300:1150;
                        if(changed.WaitOne(delay))Thread.Sleep(30);
                    }
                }
            }catch{lock(gate){current=null;failed=!disposed;}}
            finally{changed.Dispose();}
        }
        public void Dispose(){
            lock(gate){
                if(disposed)return;
                disposed=true;current=queued=null;
                try{changed.Set();}catch(ObjectDisposedException){}
            }
        }
    }
}
