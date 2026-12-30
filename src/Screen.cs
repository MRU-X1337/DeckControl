using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DeckControl {
    internal sealed class View {
        internal readonly AudioInfo[] Audio={new AudioInfo(),new AudioInfo(),new AudioInfo(),new AudioInfo(),new AudioInfo()};
        internal int Inbox=-1;
        internal string Chats="";
        internal bool TeamsMuted,TeamsSharing,MicUnknown,ShareUnknown;
        internal DateTime Utc;
        internal Forecast WeatherData;
        internal bool ForecastOpen,VolumeOverlay,Muted,Deafened,Sharing;
        internal Track Song=new Track();
        internal SensorInfo Stats=new SensorInfo();
    }

    // One cached frame per physical surface. Comparisons are done before
    // drawing or encoding, so new telemetry with unchanged pixels costs no USB I/O.
    internal sealed class ScreenFrames : IDisposable {
        // Value fields rather than formatted strings keep idle redraw checks allocation-free.
        struct Tag {
            public string Role,Title,Subtitle,Presence;
            public int First,Second,Flags;
            public byte[] Icon;
            public object Source;
        }
        readonly Tag[] tags=new Tag[12];
        readonly byte[][] frames=new byte[12][];
        readonly Art art;
        readonly Action<int,byte[]> write;
        public ScreenFrames(Color theme,Action<int,byte[]> output){art=new Art(theme);write=output;}
        public void Dispose(){art.Dispose();}
        internal void Trim(){art.Trim();}
        internal void Refresh(){Array.Clear(tags,0,tags.Length);}
        internal void Blank(){
            Refresh();art.Trim();
            for(int i=0;i<12;i++)Send(i,art.Fixed(i<8?"":"strip-off",false));
        }
        internal byte[] Frame(int i){return frames[i];}
        bool New(int slot,string role,int first=0,int second=0,int flags=0,string title=null,
                 string subtitle=null,byte[] icon=null,object source=null,string presence=null){
            var old=tags[slot];
            if(old.Role==role&&old.First==first&&old.Second==second&&old.Flags==flags&&old.Title==title&&
               old.Subtitle==subtitle&&old.Presence==presence&&Object.ReferenceEquals(old.Source,source)&&
               (old.Icon==icon||(icon!=null&&old.Icon!=null&&icon.Length==old.Icon.Length&&old.Icon.SequenceEqual(icon))))return false;
            tags[slot]=new Tag{Role=role,First=first,Second=second,Flags=flags,Title=title,Subtitle=subtitle,Icon=icon,Source=source,Presence=presence};
            return true;
        }
        void Send(int slot,byte[] jpeg){frames[slot]=jpeg;if(write!=null)write(slot,jpeg);}
        internal void Paint(Page page, View v){
            try{
                for(int i=0;i<8;i++){
                    string a=page.Keys[i];var s=v.Stats;
                    switch(a){
                    case "cpu":case "gpu":case "ram":
                        int amount=Art.Number(a=="cpu"?s.Cpu:a=="ram"?s.Ram:s.Gpu,100);
                        int temp=Art.Number(a=="cpu"?s.CpuTemp:a=="ram"?s.RamTemp:s.GpuTemp,150);
                        if(New(i,a,amount,temp))Send(i,art.Meter(a,amount,temp));break;
                    case "fps":
                        int rate=Art.Number(s.Fps,99999);
                        if(New(i,a,rate,title:s.App,icon:s.Icon))Send(i,art.Fps(rate,s.App,s.Icon));break;
                    case "weather":
                        bool stale=v.WeatherData!=null&&v.Utc-v.WeatherData.When>TimeSpan.FromMinutes(45);
                        if(New(i,a,unchecked((int)(v.Utc.Ticks/TimeSpan.TicksPerMinute)),v.ForecastOpen?1:0,stale?1:0,source:v.WeatherData))
                            Send(i,art.Clock(v.Utc,v.WeatherData,v.ForecastOpen));break;
                    case "outlook":
                        if(New(i,a,v.Inbox))Send(i,art.Counter(a,v.Inbox));break;
                    case "teams":
                        if(New(i,a,title:v.Chats))Send(i,art.Counter(a,1,v.Chats));break;
                    default:
                        bool state=a=="mute"?v.Muted:a=="share"?v.Sharing:a=="teamsmute"?v.TeamsMuted:
                                   a=="teamsshare"?v.TeamsSharing:a=="deafen"&&v.Deafened;
                        bool unknown=(a=="mute"||a=="teamsmute")?v.MicUnknown:(a=="share"||a=="teamsshare")&&v.ShareUnknown;
                        if(New(i,a,unknown?2:state?1:0))Send(i,art.Fixed(a,!unknown&&state,unknown));break;
                    }
                }
                for(int i=0;i<4;i++){
                    string a=page.Dials[i];int id=8+i;
                    if(a==""){
                        if(New(id,"blank"))Send(id,art.Fixed("strip-off",false));continue;
                    }
                    var output=v.Audio[Array.IndexOf(DeckConfig.Roles,a)];
                    int volume=output.Available?(output.Muted?-2:output.Volume):-1;
                    if((a=="discord"||a=="teams"||(a=="spotify"&&v.VolumeOverlay))&&output.Closed){
                        if(New(id,"closed",title:a))Send(id,art.Closed(a));
                        continue;
                    }
                    if(a=="spotify"){
                        var t=v.Song;
                        bool update=v.VolumeOverlay?New(id,"volume",volume):
                            !t.Running?New(id,"closed",title:a):New(id,a,t.Position,t.Duration,
                                (t.Playing?1:0)|(t.Shuffle?2:0)|(t.Repeat<<2),t.Title,t.Artist,t.Cover);
                        if(update)Send(id,art.Music(t,output,v.VolumeOverlay));
                    }else if(New(id,a,volume,title:output.Name,subtitle:output.Weekly,icon:output.Icon,presence:output.Presence))
                        Send(id,art.Volume(output,a));
                }
            }catch{Refresh();throw;}
        }
        internal static View Example(){
            var now=new DateTime(2024,1,1,12,0,0,DateTimeKind.Utc);
            var view=new View{Utc=now,WeatherData=new Forecast{When=now,Temperature=3,Code=63,Light=false,
                Days=new[]{new Day{Date=now.Date,Min=-1,Max=4,Code=63},new Day{Date=now.Date.AddDays(1),Min=0,Max=6,Code=2},
                new Day{Date=now.Date.AddDays(2),Min=-2,Max=5,Code=0}}}};
            view.Stats=new SensorInfo{Cpu=6,CpuTemp=43,Gpu=23,GpuTemp=52,Ram=39,RamTemp=31,Fps=120,App="Demo",Icon=AudioWindow.IconBytes("volume")};
            view.Audio[0]=new AudioInfo{Available=true,Name="System Volume",Volume=70,Icon=AudioWindow.IconBytes("winspeaker")};
            view.Audio[1]=new AudioInfo{Available=true,Name="Spotify",Volume=45,Icon=AudioWindow.IconBytes("spotify")};
            view.Audio[2]=new AudioInfo{Available=true,Name="Discord",Volume=85,Icon=AudioWindow.IconBytes("discord"),Presence="online"};
            view.Audio[3]=new AudioInfo{Available=true,Name="Demo",Volume=100,Icon=view.Stats.Icon};
            view.Audio[4]=new AudioInfo{Available=true,Name="Teams",Volume=80,Icon=AudioWindow.IconBytes("teams"),Presence="busy"};
            view.Inbox=3;view.Chats="5";
            return view;
        }
        static GraphicsPath Round(Rectangle r,int radius){
            var p=new GraphicsPath();
            int d=radius*2;p.AddArc(r.Left,r.Top,d,d,180,90);p.AddArc(r.Right-d,r.Top,d,d,270,90);
            p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.Left,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
        }
        internal Bitmap Preview(){
            var b=new Bitmap(868,470);
            using(var g=Graphics.FromImage(b)){
                g.Clear(Color.FromArgb(29,31,34));g.SmoothingMode=SmoothingMode.AntiAlias;
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                for(int i=0;i<9;i++){
                    bool strip=i==8;int x=strip?34:74+200*(i%4);int y=strip?339:36+150*(i/4);
                    var rect=new Rectangle(x,y,strip?800:120,strip?100:120);
                    using(var border=Round(rect,strip?9:22))
                    using(var edge=new Pen(Color.FromArgb(68,71,77),6)){
                        g.DrawPath(edge,border);
                        var state=g.Save();
                        g.SetClip(border);
                        for(int j=0;j<(strip?4:1);j++){
                            using(var input=new MemoryStream(frames[i+j]))
                            using(var img=Image.FromStream(input)){g.DrawImageUnscaled(img,x+j*200,y);}
                        }
                        g.Restore(state);
                    }
                }
            }
            return b;
        }
    }
}
