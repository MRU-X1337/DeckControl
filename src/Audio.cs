using System;

using System.Diagnostics;

namespace DeckControl
{
    internal sealed class AudioInfo {
        public string Name;
        public int Volume;
        public bool Muted;
        public bool Available;
        public byte[] Icon;
        public string Weekly;
        public bool Closed;
        public string Presence="";
    }

    // One instance for all four dials, called from a single MTA thread.
    internal sealed class DeckAudio : IDisposable {
        readonly AudioMixer mixer=new AudioMixer();
        readonly AudioWindow focus=new AudioWindow();
        readonly AudioWeek weekly=new AudioWeek();
        bool disposed;
        bool hadCodex;
        static readonly string[] Names={"System Volume","Spotify","Discord","Windows","Teams"};
        static readonly string[] Marks={"winspeaker","spotify","discord","volume","teams"};
        readonly string[] sample=new string[5];
        readonly long[] validUntil=new long[5],openAfter=new long[5];

        internal static int Route(int dial,string process) {
            if(dial!=3)return dial;
            switch(process) {
                case "spotify":return 1;
                case "discord":return 2;
                case "ms-teams":case "teams":case "msteams":case "teams2":return 4;
                default:return 3; // Never infer an audio session from a website title.
            }
        }
        internal static int Steps(int dial,int ticks) {
            int amount=Math.Max(-100,Math.Min(100,ticks));
            return dial==2 || dial==4 ? Math.Max(-100,Math.Min(100,5*amount)) : amount;
        }
        internal static void Decode(string sample,AudioInfo result) {
            if(String.IsNullOrEmpty(sample))return;
            string[] fields=sample.Split('|');
            int value;
            if(fields.Length!=3 || !Int32.TryParse(fields[0],out value) ||
                (fields[1]!="0" && fields[1]!="1"))return;
            result.Closed=value==-1 && fields[2]=="closed";
            if(value<0 || value>100)return;
            result.Available=true;
            result.Muted=fields[1]=="1";
            result.Volume=value;
        }
        string Query(int route,int dial,int ticks,bool toggle) {
            // Share a snapshot between fixed and foreground dials in a redraw.
            // A second rotation is never satisfied from this cache.
            if(ticks==0 && !toggle && Stopwatch.GetTimestamp()<validUntil[route])
                return sample[route];
            validUntil[route]=0;
            string level=AudioApps.Query(route,Steps(dial,ticks),toggle,dial==3?focus:null);
            sample[route]=level;
            validUntil[route]=Stopwatch.GetTimestamp()+Stopwatch.Frequency/10;
            return level;
        }

        internal AudioInfo Read(int dial) {
            if(dial<0 || dial>4)throw new ArgumentOutOfRangeException("dial");
            var result=new AudioInfo {Name=Names[dial],Icon=AudioWindow.IconBytes(Marks[dial])};
            if(disposed)return result;
            try {
                if(dial==3) {
                    focus.Capture();
                    bool current=focus.IsCurrent();
                    bool codex=StoreProfile.AllowQuota && current && !String.IsNullOrEmpty(focus.Package);
                    if(hadCodex && !codex)weekly.Idle();
                    hadCodex=codex;
                    result.Name=focus.Label;
                    result.Icon=focus.IconData??result.Icon;
                    if(codex){
                        result.Name="ChatGPT";
                        result.Icon=AudioWindow.IconBytes("chatgpt")??result.Icon;
                        result.Weekly=weekly.Label(focus.Package);
                    }
                    if(!current)return result;
                }
                int route=Route(dial,focus.ProcessName);
                if(route==0 || route==3) {
                    if(route==0)TeamsAudio.PollPending();
                    mixer.Read(dial,focus,result);
                } else {
                    Decode(Query(route,dial,0,false),result);
                    if(route==2 || route==4)result.Presence=ChatPresence.Read(route==2,result.Closed);
                }
            } catch(Exception) {
                mixer.Dispose();
                result.Available=false;
            }
            return result;
        }
        public bool OpenIfClosed(int dial) {
            if(disposed || (dial!=1 && dial!=2 && dial!=4))return false;
            try{
                // Recheck, including hidden tray windows, at the physical press.
                if(!AudioApps.Closed(dial))return false;
                if(Stopwatch.GetTimestamp()<openAfter[dial])return true;
                if(!AudioApps.Launch(dial))return false;
                openAfter[dial]=Stopwatch.GetTimestamp()+4*Stopwatch.Frequency;
                validUntil[dial]=0;
                return true;
            }catch(Exception){return false;}
        }
        internal void Change(int dial,int ticks,bool toggle) {
            if(dial<0 || dial>4)throw new ArgumentOutOfRangeException("dial");
            if(disposed || (ticks==0 && !toggle))return;
            try {
                if(dial==3) {
                    focus.Capture();
                    if(!focus.IsCurrent())return;
                }
                int route=Route(dial,focus.ProcessName);
                if(route==0 || route==3)mixer.Change(dial,focus,Steps(dial,ticks),toggle);
                else Query(route,dial,ticks,toggle);
            } catch(Exception) { mixer.Dispose(); }
        }
        internal void Refresh(int dial) {
            if(disposed)return;
            Array.Clear(validUntil,0,validUntil.Length);
            if(dial==3) {
                focus.Invalidate();
                weekly.Refresh();
            }
            mixer.Dispose();
        }
        internal void Idle() {
            if(disposed)return;
            hadCodex=false;
            ChatPresence.Read(false,true);
            ChatPresence.Read(true,true);
            Array.Clear(validUntil,0,validUntil.Length);
            SpotifySlider.Reset();
            mixer.Dispose();
            weekly.Idle();
        }
        public void Dispose() {
            if(disposed)return;
            disposed=true;
            SpotifySlider.Reset();
            weekly.Dispose();
            mixer.Dispose();
        }
    }
}
