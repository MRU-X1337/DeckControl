using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Session=Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager=Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Repeat=Windows.Media.MediaPlaybackAutoRepeatMode;

namespace DeckControl {
    internal sealed class Track {
        public bool Running,Playing,Shuffle;
        public int Repeat,Position,Duration;
        internal int Generation;
        public string Title="",Artist="";
        public byte[] Cover;
        public static string Time(int seconds){
            if(seconds>59999)return "999+";
            seconds=Math.Max(0,seconds);
            return (seconds/60)+":"+(seconds%60).ToString("00");
        }
    }

    // Only address the native Spotify session. No global media shortcuts that
    // might advance a browser video or a different media player.
    internal sealed class SpotifyPlayer : IDisposable {
        internal enum Command { Toggle, Next, Previous, Shuffle, Repeat }
        readonly object gate=new object();
        struct Job {internal Command Action; internal int Generation; internal long Issued;}
        readonly Queue<Job> jobs=new Queue<Job>();
        readonly AutoResetEvent changed=new AutoResetEvent(false);
        Manager manager; Session current;
        volatile bool running=true,meta=true,active;
        volatile Track latest=new Track();
        readonly Thread worker;
        DateTime managerRetry,checkProcess,metadataDue;
        bool appOpen;
        int generation;
        long launchAfter;
        string title="",artist="";
        byte[] art;
        public SpotifyPlayer(){
            worker=new Thread(Run){Name="DeckControl.Media",IsBackground=true};
            worker.SetApartmentState(ApartmentState.MTA);worker.Start();
        }
        public Track Read(){return latest;}
        public void Visible(bool value){
            if(active==value)return;
            lock(gate){active=value;if(!value)jobs.Clear();}
            changed.Set();
        }
        public void Send(Command c){
            lock(gate){
                if(!running||!active||jobs.Count>=8)return;
                jobs.Enqueue(new Job{Action=c,Generation=latest.Generation,Issued=Stopwatch.GetTimestamp()});
            }
            Wake();
        }
        T Wait<T>(IAsyncOperation<T> op){
            try{
                var timer=Stopwatch.StartNew();
                while(op.Status==AsyncStatus.Started){
                    if(!running||!active||timer.ElapsedMilliseconds>2500){op.Cancel();throw new TimeoutException();}
                    Thread.Sleep(10);
                }
                return op.GetResults();
            }finally{try{op.Close();}catch{}}
        }
        static bool IsSpotify(string aumid){
            return !string.IsNullOrEmpty(aumid)&&
             (aumid.Equals("Spotify",StringComparison.OrdinalIgnoreCase)||
              aumid.Equals("Spotify.exe",StringComparison.OrdinalIgnoreCase)||
              aumid.Equals("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",StringComparison.OrdinalIgnoreCase)||
              (aumid.Length>3 && aumid[1]==':' && aumid[2]=='\\' &&
               aumid.EndsWith(@"\Spotify.exe",StringComparison.OrdinalIgnoreCase))||
              aumid.Equals("Spotify.Spotify",StringComparison.OrdinalIgnoreCase));
        }
        internal static bool Matches(string source){return IsSpotify(source);}
        void SessionsChanged(Manager sender,SessionsChangedEventArgs e){Wake();}
        void Changed(Session s,MediaPropertiesChangedEventArgs e){meta=true;Wake();}
        void Changed(Session s,PlaybackInfoChangedEventArgs e){Wake();}
        void Wake(){if(running)try{changed.Set();}catch(ObjectDisposedException){}}
        void Select(Session s){
            if(object.ReferenceEquals(current,s))return;
            if(current!=null){
                try{current.MediaPropertiesChanged-=Changed;}catch{}
                try{current.PlaybackInfoChanged-=Changed;}catch{}
            }
            current=s;meta=true;title="";artist="";art=null;
            generation=generation==Int32.MaxValue?1:generation+1;
            checkProcess=DateTime.MinValue;
            if(s!=null){
                try{s.MediaPropertiesChanged+=Changed;s.PlaybackInfoChanged+=Changed;}catch{}
            }
        }
        void Detach(){
            Select(null);
            if(manager!=null)try{manager.SessionsChanged-=SessionsChanged;}catch{}
            manager=null;
        }
        void UpdateSession(){
            if(manager==null&&DateTime.UtcNow>=managerRetry){
                managerRetry=DateTime.UtcNow.AddSeconds(12);
                manager=Wait(Manager.RequestAsync());
                try{manager.SessionsChanged+=SessionsChanged;}catch{}
            }
            Session candidate=null;
            if(manager!=null)foreach(var s in manager.GetSessions()){
                if(!IsSpotify(s.SourceAppUserModelId))continue;
                var status=s.GetPlaybackInfo().PlaybackStatus;
                if(status==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed)continue;
                candidate=s;
                if(status==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)break;
            }
            Select(candidate);
        }
        byte[] Album(IRandomAccessStreamReference reference){
            if(reference==null)return null;
            using(var src=Wait(reference.OpenReadAsync())){
                var size=src.Size;
                if(size<32||size>4*1024*1024)return null;
                using(var r=new DataReader(src)){
                    var count=Wait<uint>(r.LoadAsync((uint)size));
                    if(count!=size)return null;
                    byte[] data=new byte[count];r.ReadBytes(data);
                    using(var stream=new MemoryStream(data))
                    using(var img=Image.FromStream(stream,false,false)){
                        if(img.Width>4096||img.Height>4096)return null;
                        int side=Math.Min(img.Width,img.Height);
                        using(var thumb=new Bitmap(56,56))
                        using(var dest=new MemoryStream()){
                            using(var g=Graphics.FromImage(thumb)){
                                g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                g.DrawImage(img,new Rectangle(0,0,56,56),
                                    new Rectangle((img.Width-side)/2,(img.Height-side)/2,side,side),GraphicsUnit.Pixel);
                            }
                            thumb.Save(dest,ImageFormat.Png);return dest.ToArray();
                        }
                    }
                }
            }
        }
        void Launch(){
            long now=Stopwatch.GetTimestamp();
            if(now<launchAfter)return;
            launchAfter=now+4*Stopwatch.Frequency;
            checkProcess=DateTime.MinValue;
            try{using(var p=Process.Start(new ProcessStartInfo("spotify:"){UseShellExecute=true})){}}
            catch{var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Spotify","Spotify.exe");
                if(File.Exists(exe))using(var p=Process.Start(exe)){}}
        }
        [DllImport("user32.dll",SetLastError=true)]
        static extern IntPtr SendMessageTimeout(IntPtr w,uint m,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);
        static void Direct(Command command){
            int n=command==Command.Next?11:command==Command.Previous?12:command==Command.Toggle?14:0;
            if(n==0)return;
            int session;
            using(var here=Process.GetCurrentProcess())session=here.SessionId;
            var all=Process.GetProcessesByName("Spotify");
            try{foreach(var p in all){
                if(p.SessionId!=session||p.MainWindowHandle==IntPtr.Zero)continue;
                IntPtr ignored;
                SendMessageTimeout(p.MainWindowHandle,0x0319,p.MainWindowHandle,new IntPtr(n<<16),2,300,out ignored);return;
            }}finally{foreach(var p in all)p.Dispose();}
        }
        void Execute(Job job){
            if(!running||!active||Stopwatch.GetTimestamp()-job.Issued>Stopwatch.Frequency*3/2)return;
            var s=current;
            if(s==null){if(job.Generation==0)Launch();return;}
            if(job.Generation!=generation||!IsSpotify(s.SourceAppUserModelId))return;
            Command command=job.Action;
            bool ok;
            switch(command){
                case Command.Next:ok=Wait(s.TrySkipNextAsync());break;
                case Command.Previous:ok=Wait(s.TrySkipPreviousAsync());break;
                case Command.Shuffle:ok=Wait(s.TryChangeShuffleActiveAsync(!(s.GetPlaybackInfo().IsShuffleActive??false)));break;
                case Command.Repeat:
                    var state=s.GetPlaybackInfo().AutoRepeatMode??Repeat.None;
                    ok=Wait(s.TryChangeAutoRepeatModeAsync(state==Repeat.None?Repeat.List:state==Repeat.List?Repeat.Track:Repeat.None));break;
                default:ok=Wait(s.TryTogglePlayPauseAsync());break;
            }
            if(!ok)Direct(command);
            if(command==Command.Next||command==Command.Previous)meta=true;
        }
        internal static int Progress(double position,int duration,bool playing,double age,double rate){
            if(playing&&age>0&&age<86400&&rate>0&&rate<=16)position+=age*rate;
            if(Double.IsNaN(position)||duration<=0)return 0;
            return (int)Math.Min(duration,Math.Max(0,position));
        }
        void Sample(){
            if(current==null){
                if(DateTime.UtcNow>=checkProcess){
                    appOpen=AudioApps.SpotifyRunning();checkProcess=DateTime.UtcNow.AddMilliseconds(1800);
                    latest=new Track{Running=appOpen};
                }
                return;
            }
            appOpen=true;
            var info=current.GetPlaybackInfo();
            bool playing=info.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if(meta||DateTime.UtcNow>=metadataDue){
                bool refreshArt=meta;
                meta=false;metadataDue=DateTime.UtcNow.AddSeconds(20);
                try{
                    var t=Wait(current.TryGetMediaPropertiesAsync());
                    if(refreshArt||art==null||title!=t.Title||artist!=t.Artist){
                        art=null;try{art=Album(t.Thumbnail);}catch{}
                    }
                    title=t.Title??"";artist=t.Artist??"";
                }catch{title=artist="";art=null;}
                if(title.Length==0)metadataDue=DateTime.UtcNow.AddSeconds(2);
            }
            int len=0,pos=0;
            try{
                var tl=current.GetTimelineProperties();
                len=(int)Math.Min(Int32.MaxValue,Math.Max(0,(tl.EndTime-tl.StartTime).TotalSeconds));
                pos=Progress((tl.Position-tl.StartTime).TotalSeconds,len,playing,
                    (DateTimeOffset.UtcNow-tl.LastUpdatedTime).TotalSeconds,info.PlaybackRate??1);
            }catch{}
            var repeat=info.AutoRepeatMode??Repeat.None;
            latest=new Track{Generation=generation,Running=true,Playing=playing,Title=title,Artist=artist,Cover=art,Duration=len,
                Position=pos,Shuffle=info.IsShuffleActive??false,
                Repeat=repeat==Repeat.Track?2:repeat==Repeat.List?1:0};
        }
        void Run(){
            try{
                while(running){
                    if(!active){Detach();checkProcess=managerRetry=DateTime.MinValue;latest=new Track();changed.WaitOne();continue;}
                    try{
                        try{UpdateSession();}catch{Detach();}
                        for(int i=0;i<8;i++){
                            Job c;
                            lock(gate){if(!running||jobs.Count==0||!active)break;c=jobs.Dequeue();}
                            try{Execute(c);}catch{}
                        }
                        if(running&&active)Sample();
                    }catch{Detach();latest=new Track{Running=appOpen};}
                    if(!running)break;
                    changed.WaitOne(latest.Playing?900:current==null?1800:2600);
                }
            }finally{Detach();}
        }
        public void Dispose(){
            lock(gate){running=false;active=false;jobs.Clear();}
            changed.Set();if(worker.Join(500))changed.Dispose();
        }
    }
}
