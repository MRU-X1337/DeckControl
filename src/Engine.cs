using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Sp=DeckControl.SpotifyPlayer.Command;

namespace DeckControl {
    internal sealed class Clicks {
        int count;long last,down;
        bool pressed,cancelled;
        public bool Held {get{return pressed;}}
        public void Clear(){count=0;pressed=cancelled=false;}
        public void Push(long ms){if(!pressed){pressed=true;cancelled=false;down=ms;}}
        public void Release(long ms){
            if(!pressed)return;
            pressed=false;
            if(cancelled){count=0;return;}
            if(ms-down>=550)count=4;else count++;
            last=ms;
        }
        public bool Long(long ms){return pressed&&!cancelled&&ms-down>=550;}
        public void Cancel(){cancelled=true;count=0;}
        public int Due(long ms,int max){
            if(pressed||count==0||(count<max&&ms-last<265))return 0;
            int n=count;count=0;return n;
        }
        public int Delay(long ms,int max){
            if(pressed&&!cancelled)return (int)Math.Max(0,550-(ms-down));
            if(!pressed&&count!=0)return count>=max?0:(int)Math.Max(0,265-(ms-last));
            return Int32.MaxValue;
        }
    }

    internal sealed class Engine : IDisposable {
        readonly DeckConfig config;
        readonly InputGate inputGate=new InputGate();
        readonly DeckDevice usb=new DeckDevice();
        readonly BlockingCollection<Action> events=new BlockingCollection<Action>();
        readonly Thread thread;
        readonly Stopwatch elapsed=Stopwatch.StartNew();
        readonly View model=new View();
        readonly Weather weather=new Weather();
        readonly Clicks nextButton=new Clicks(),playerDial=new Clicks();
        readonly ScreenFrames frames;
        readonly DeckAudio audio=new DeckAudio();
        readonly DeckSensors metrics=new DeckSensors();
        readonly OfficeCounters counters=new OfficeCounters();
        MeetingControls localDiscord,localTeams;
        volatile bool locked,sessionBlocked;
        SpotifyPlayer spotify;
        volatile bool stopping;
        volatile int page;
        volatile string lastNotice="",discordText="";
        volatile bool active;
        bool staticPage;
        volatile bool sleeping;
        long lastDeckInput,nextIdleCheck;
        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public uint Size,Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput input);
        int switching;
        long forecastUntil,levelUntil,lastAudio,lastSensors;
        long lastSkip=-200;
        public bool Connected{get{return usb.Connected;}}
        public int Current{get{return page;}}
        internal string Status{get{return (usb.Connected?(sleeping?"Verbunden, Ruhemodus":"Verbunden"):String.IsNullOrEmpty(usb.LastError)?"Warte auf Stream Deck +":usb.LastError);}}
        internal string DiscordStatus{get{return discordText;}}
        internal string Notice{get{return lastNotice;}}
        Page CurrentPage{get{return config.Pages[page];}}
        public Engine(DeckConfig c){
            config=c;page=c.FirstPage();
            frames=new ScreenFrames(c.Theme,(slot,img)=>{if(slot<8)usb.SetKey(slot,img);else usb.SetStrip((slot-8)*200,200,img);});
            usb.Connection+=b=>Post(()=>Connection(b));
            usb.Turn+=(i,ticks)=>PostInput(()=>Turn(i,ticks));
            usb.Press+=(i,pressed)=>PostInput(()=>{if(inputGate.Edge(i,pressed,true))Press(i,pressed);});
            usb.Swipe+=(x,y,x2,y2)=>PostInput(()=>Select(config.SwipeTarget(page,x,y,x2,y2)));
            usb.Touch+=(x,y,hold)=>PostInput(()=>Tap(x,y,hold));
            usb.Key+=(i,b)=>PostInput(()=>{if(inputGate.Edge(i,b,false))Key(i,b);});
            thread=new Thread(Run){Name="DeckControl Controller",IsBackground=true};
            thread.SetApartmentState(ApartmentState.MTA);
        }
        internal void Start(){locked=!ConsoleSession.Local();thread.Start();usb.Start();}
        void Post(Action act){if(!stopping)try{events.TryAdd(act);}catch(InvalidOperationException){}}
        internal void SessionLock(bool value){
            sessionBlocked=value;
            if(value)locked=true;
            Post(()=>{
                locked=value||!ConsoleSession.Local();
                if(locked){frames.Blank();Suspend();}
                else if(usb.Connected)Connection(true);
            });
        }
        void PostInput(Action act){
            if(locked)return;
            long report=usb.Report;
            Post(()=>{
                if(!active||!usb.Connected||locked||!ConsoleSession.Local())return;
                lastDeckInput=elapsed.ElapsedMilliseconds;
                if(!inputGate.Accept(report,sleeping)){if(sleeping)Wake();return;}
                act();
            });
        }
        void Wake(){
            sleeping=false;frames.Refresh();Configure();
        }
        bool Idle(long ms){
            if(config.SleepMinutes==0||ms<nextIdleCheck)return sleeping;
            nextIdleCheck=ms+(sleeping?650:2000);
            LastInput input=new LastInput{Size=8};
            uint delay=(uint)config.SleepMinutes*60000U;
            bool idle=ms-lastDeckInput>=delay&&GetLastInputInfo(ref input)&&unchecked((uint)Environment.TickCount-input.Time)>=delay;
            if(idle&&!sleeping){
                sleeping=true;nextIdleCheck=ms+650;
                metrics.Stop();audio.Idle();CloseChat();nextButton.Clear();playerDial.Clear();
                if(spotify!=null)spotify.Visible(false);
                frames.Blank();
            }else if(!idle&&sleeping)Wake();
            return sleeping;
        }
        public void Go(int index){Post(()=>{if(locked)return;lastDeckInput=elapsed.ElapsedMilliseconds;if(sleeping)Wake();Select(index);});}
        void Select(int index){
            if(index<0||index>=config.Pages.Length||index==page)return;
            page=index;config.Save(index);lastNotice="";
            if(active)Configure();
        }
        void Connection(bool on){
            if(locked||!ConsoleSession.Local()){locked=true;frames.Blank();Suspend();return;}
            active=on;sleeping=false;lastDeckInput=elapsed.ElapsedMilliseconds;
            if(on){lastNotice="";frames.Refresh();Configure();}
            else{Suspend();}
        }
        bool MeetingAllowed(bool isDiscord){
            if(!active||sleeping||sessionBlocked||stopping||locked||!usb.Connected)return false;
            Page visible=CurrentPage;
            return (isDiscord?visible.HasDiscord:visible.HasTeams)&&ConsoleSession.Local();
        }
        void Configure(){
            inputGate.Clear();
            var p=CurrentPage;
            counters.Reset();model.Inbox=-1;model.Chats="";
            model.TeamsMuted=model.TeamsSharing=false;
            model.MicUnknown=model.ShareUnknown=false;
            if(p.HasTeams){
                if(localTeams==null)localTeams=new MeetingControls(false,()=>MeetingAllowed(false));
            }else if(localTeams!=null){localTeams.Dispose();localTeams=null;}
            nextButton.Clear();playerDial.Clear();forecastUntil=levelUntil=0;
            lastAudio=lastSensors=-1000;
            if(p.HasMetrics)metrics.Start();else metrics.Stop();
            if(!p.HasAudio){audio.Idle();frames.Trim();}
            if(!p.HasMetrics)model.Stats=new SensorInfo();
            bool play=p.HasDial("spotify")||p.HasKey("spotify");
            if(play&&spotify==null)spotify=new SpotifyPlayer();
            if(spotify!=null)spotify.Visible(play);
            if(!play)model.Song=new Track();
            staticPage=!play&&!p.HasWeather&&!p.HasMetrics&&!p.HasAudio&&!p.HasDiscord&&!p.HasTeams&&!p.HasKey("outlook")&&!p.HasKey("teams");
            if(p.HasDiscord){
                if(localDiscord==null)localDiscord=new MeetingControls(true,()=>MeetingAllowed(true));
            }else if(localDiscord!=null){localDiscord.Dispose();localDiscord=null;}
            discordText="";
        }
        void CloseChat(){
            if(localTeams!=null){localTeams.Dispose();localTeams=null;}
            if(localDiscord!=null){localDiscord.Dispose();localDiscord=null;}
            counters.Reset();discordText="";
        }
        void Suspend(){
            active=false;inputGate.Clear();nextButton.Clear();playerDial.Clear();
            metrics.Stop();CloseChat();
            if(spotify!=null){spotify.Dispose();spotify=null;}
            audio.Idle();frames.Trim();discordText="";
        }
        void Display(string action){
            if(Interlocked.CompareExchange(ref switching,1,0)!=0)return;
            ThreadPool.QueueUserWorkItem(_=>{
                try{
                    if(!usb.Connected||stopping||locked||!ConsoleSession.Local())return;
                    switch(action){
                        case "tv": TvSwitch.Toggle();break;
                        case "monitor1":MonitorSwitch.Toggle(1);break;
                        case "monitor2":MonitorSwitch.Toggle(2);break;
                        case "monitor3":MonitorSwitch.Toggle(3);break;
                    }
                }catch{lastNotice="Bildschirmwechsel fehlgeschlagen.";}
                finally{Interlocked.Exchange(ref switching,0);}
            });
        }
        void Key(int i,bool down){
            if(!active||!usb.Connected)return;
            string type=CurrentPage.Keys[i];long now=elapsed.ElapsedMilliseconds;
            switch(type){
            case "tv":case "monitor1":case "monitor2":case "monitor3":if(down)Display(type);break;
            case "weather":
                if(down)forecastUntil=now<forecastUntil?0:now+8000;
                break;
            case "spotify":
                if(down)nextButton.Push(now);else nextButton.Release(now);break;
            case "mute":case "share":
                if(localDiscord!=null){
                    if(down)lastNotice=localDiscord.Click(type=="share")?"":"Discord-Steuerelement nicht eindeutig verfügbar.";
                }
                else if(down)lastNotice="Discord ist noch nicht verbunden.";
                break;
            case "teamsmute":case "teamsshare":
                if(down)lastNotice=(localTeams!=null&&localTeams.Click(type=="teamsshare"))?"":"Teams-Steuerung im Meeting noch nicht verfügbar.";
                break;
            case "outlook":case "teams":case "windowsapp":case "onenote":case "web":case "camera":
                if(down)ThreadPool.QueueUserWorkItem(_=>{
                    try{if(!locked&&!stopping&&usb.Connected&&ConsoleSession.Local())Shortcuts.Open(type);}
                    catch{lastNotice="Start fehlgeschlagen ("+type+").";}
                });
                break;
            case "fps":case "ram":case "cpu":case "gpu":if(down)lastSensors=-1000;break;
            }
        }
        void Turn(int i,int ticks){
            if(!active||!usb.Connected||ticks==0)return;
            var role=CurrentPage.Dials[i];
            if(role=="")return;
            if(role=="spotify"&&playerDial.Held){
                playerDial.Cancel();
                long now=elapsed.ElapsedMilliseconds;
                if(now-lastSkip>=200){lastSkip=now;spotify.Send(ticks>0?Sp.Next:Sp.Previous);}
                return;
            }
            audio.Change(Array.IndexOf(DeckConfig.Roles,role),ticks,false);
            if(role=="spotify")levelUntil=elapsed.ElapsedMilliseconds+1600;
            lastAudio=-1000;
        }
        void Press(int i,bool down){
            if(!active||!usb.Connected)return;
            string role=CurrentPage.Dials[i];
            if(role=="")return;
            int id=Array.IndexOf(DeckConfig.Roles,role);
            if(down&&audio.OpenIfClosed(id)){if(id==1)playerDial.Clear();lastAudio=-1000;return;}
            if(id==1){
                if(down)playerDial.Push(elapsed.ElapsedMilliseconds);
                else {playerDial.Release(elapsed.ElapsedMilliseconds);levelUntil=0;}
            }else if(down)audio.Change(id,0,true);
            lastAudio=-1000;
        }
        internal static Sp SpotifyTouch(int x,int y,bool overlay){
            bool bar=!overlay&&y>=49&&y<=81;
            return bar&&x>=52&&x<=84?Sp.Shuffle:bar&&x>=116&&x<=148?Sp.Repeat:Sp.Toggle;
        }
        void Tap(int x,int y,bool hold){
            if(!active||!usb.Connected||x<0||x>=800)return;
            int id=Array.IndexOf(DeckConfig.Roles,CurrentPage.Dials[x/200]);
            if(id<0)return;
            lastAudio=-1000;
            if(!hold&&audio.OpenIfClosed(id))return;
            if(id==1&&spotify!=null){
                long now=elapsed.ElapsedMilliseconds;
                if(hold)levelUntil=now+1650;
                else spotify.Send(SpotifyTouch(x%200,y,now<levelUntil));
            }else if(hold)audio.Refresh(id);else audio.Change(id,0,true);
        }
        internal static void DispatchMusic(long ms,Clicks button,Clicks dial,Action<Sp> send,Action showVolume){
            if(button.Long(ms)){button.Cancel();send(Sp.Previous);}
            int n=button.Due(ms,3);
            if(n!=0)send(n>=3?Sp.Previous:Sp.Next);
            if(dial.Long(ms)){dial.Cancel();showVolume();}
            int m=dial.Due(ms,3);
            if(m==1)send(Sp.Toggle);else if(m==2)send(Sp.Next);else if(m==3)send(Sp.Previous);
        }
        int Tick(){
            Page p=CurrentPage;
            long ms=elapsed.ElapsedMilliseconds;
            if(Idle(ms))return 650;
            if(staticPage){
                frames.Paint(p,model);
                if(config.SleepMinutes==0)return Timeout.Infinite;
                // Any deck event interrupts the wait. Account for keyboard/mouse at expiry.
                long remaining=config.SleepMinutes*60000L-(ms-lastDeckInput);
                return (int)Math.Max(2000,remaining);
            }
            var now=DateTime.UtcNow;
            model.Utc=now;
            int wait=1000;
            if(spotify!=null&&(p.HasDial("spotify")||p.HasKey("spotify"))){
                DispatchMusic(ms,nextButton,playerDial,spotify.Send,()=>levelUntil=long.MaxValue);
                model.Song=spotify.Read();
                wait=Math.Min(wait,Math.Min(nextButton.Delay(ms,3),playerDial.Delay(ms,3)));
            }
            if(p.HasKey("outlook")||p.HasKey("teams")){
                counters.Poll(ms,p.HasKey("outlook"),p.HasKey("teams"));
                model.Inbox=counters.Inbox;model.Chats=counters.Chats;
            }
            if(localTeams!=null||localDiscord!=null){
                var controls=localTeams??localDiscord;
                bool? muted,sharing;
                controls.Read(out muted,out sharing);
                model.MicUnknown=!muted.HasValue;
                model.ShareUnknown=!sharing.HasValue;
                if(localTeams!=null){
                    model.TeamsMuted=muted==true;model.TeamsSharing=sharing==true;
                }else{
                    model.Muted=muted==true;model.Sharing=sharing==true;model.Deafened=false;
                }
                string title=localTeams!=null?"Teams":"Discord";
                discordText=model.MicUnknown||model.ShareUnknown?title+" · ? bedeutet Status unbekannt":"";
                if(controls.Failed())lastNotice=title+" hat die Aktion nicht bestätigt.";
                wait=Math.Min(wait,180);
            }
            model.ForecastOpen=ms<forecastUntil;
            if(model.ForecastOpen)wait=Math.Min(wait,(int)(forecastUntil-ms));
            if(!model.VolumeOverlay&&ms<levelUntil)lastAudio=-1000;
            model.VolumeOverlay=ms<levelUntil;
            if(model.VolumeOverlay&&levelUntil!=long.MaxValue)wait=Math.Min(wait,(int)(levelUntil-ms));
            if(p.HasWeather){
                model.WeatherData=weather.Read(now);
                wait=Math.Min(wait,60025-(int)((now.Ticks/TimeSpan.TicksPerMillisecond)%60000));
            }
            if(p.HasMetrics){
                int interval=p.HasKey("fps")?125:500;
                if(ms-lastSensors>=interval){lastSensors=ms;model.Stats=metrics.Read();}
                wait=(int)Math.Min(wait,interval-(ms-lastSensors));
            }
            if(p.HasAudio){
                if(ms-lastAudio>=450){
                    for(int i=0;i<DeckConfig.Roles.Length;i++){
                        if((i==1&&!model.VolumeOverlay)||!p.HasDial(DeckConfig.Roles[i]))continue;
                        model.Audio[i]=audio.Read(i);
                    }
                    lastAudio=ms;
                }
                wait=(int)Math.Min(wait,450-(ms-lastAudio));
            }
            frames.Paint(p,model);
            return Math.Max(5,wait-(int)(elapsed.ElapsedMilliseconds-ms));
        }
        void Run(){
            int wait=Timeout.Infinite;
            try{
                while(!stopping){
                    try{
                        Action item;
                        if(events.TryTake(out item,wait)){
                            int count=0;
                            do{if(stopping)return;item();}while(++count<32&&events.TryTake(out item));
                        }
                        if(stopping)break;
                        if(locked&&!sessionBlocked&&usb.Connected&&ConsoleSession.Local()){
                            locked=false;Connection(true);
                        }
                        wait=locked&&!sessionBlocked&&usb.Connected?1500:!locked&&active&&usb.Connected?Tick():Timeout.Infinite;
                    }catch(Exception e){lastNotice="Fehler bei der Aktualisierung ("+e.GetType().Name+").";wait=1500;}
                }
            }finally{
                Suspend();metrics.Dispose();audio.Dispose();frames.Dispose();

            }
        }
        public void Dispose(){
            stopping=true;events.CompleteAdding();usb.Dispose();
            if(thread.Join(6000))events.Dispose();
        }
    }
}
