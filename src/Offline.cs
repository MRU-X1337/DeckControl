using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using Cmd=DeckControl.SpotifyPlayer.Command;

namespace DeckControl {
    internal static class Offline {
        internal static Track Song(){
            return new Track{Running=true,Playing=true,Shuffle=true,Repeat=1,Title="Stadtlichter",Artist="Beispieltitel",Duration=263,Position=198};
        }
        static void Assert(bool ok,string name){if(!ok)throw new InvalidDataException(name);}
        static void Export(ScreenFrames f,string path){
            using(var preview=f.Preview())preview.Save(path,ImageFormat.Png);
        }
        internal static void Check(DeckConfig c){
            var path=Path.Combine(StoreProfile.Data,"Vorschau");
            var log=Path.Combine(StoreProfile.Data,"checks");
            Directory.CreateDirectory(path);Directory.CreateDirectory(log);
            var results=new List<string>();
            ProfileTests.Check(c);
            int count=c.Pages.Length;
            Assert(c.SwipeTarget(0,100,30,40,28)==1%count&&c.SwipeTarget(0,5,50,300,49)==count-1&&
                   c.SwipeTarget(0,50,50,58,50)==0,"Wischen");
            bool rejected=false;try{DeckConfig.Parse("{}");}catch(InvalidDataException){rejected=true;}
            Assert(rejected,"Konfiguration");
            results.Add("OK   Seiten und Wischgesten");
            Assert(SpotifyPlayer.Matches("Spotify.exe")&&SpotifyPlayer.Matches("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify")&&!SpotifyPlayer.Matches("SpotifyAB.SpotifyMusic_test!Spotify")&&
                !SpotifyPlayer.Matches("chrome.exe")&&!SpotifyPlayer.Matches("MySpotify.exe"),"Spotify");
            var key=new Clicks();var dial=new Clicks();var commands=new List<Cmd>();
            int volume=0;
            Action<long> tick=ms=>Engine.DispatchMusic(ms,key,dial,commands.Add,()=>volume++);
            key.Push(10);key.Release(60);tick(70);Assert(commands.Count==0,"Klickfenster");tick(330);
            key.Push(500);tick(1050);key.Release(1060);tick(1200);
            dial.Push(1300);dial.Release(1370);tick(1700);
            dial.Push(2000);dial.Release(2120);dial.Push(2200);dial.Release(2310);tick(2600);
            dial.Push(2800);tick(3400);dial.Release(3500);tick(3800);
            dial.Push(4100);dial.Release(4140);dial.Push(4200);dial.Release(4250);dial.Push(4300);dial.Release(4340);tick(4340);
            Assert(volume==1&&commands.SequenceEqual(new[]{Cmd.Next,Cmd.Previous,Cmd.Toggle,Cmd.Next,Cmd.Previous}),"Eingaben");
            results.Add("OK   Spotify-Zuordnung und kurze, lange, doppelte und dreifache Eingaben");
            var date=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(1700000000);
            var forecast=Weather.Parse(@"{""current"":{""time"":1700000000,""is_day"":1,""weather_code"":2,""temperature_2m"":12.7}}",date);
            Assert(forecast.Temperature==13&&forecast.Light&&Weather.Local(date)==date.ToLocalTime(),"Wetter");
            results.Add("OK   Wetterdaten und lokale Uhrzeit");
            var writes=new List<int>();
            using(var f=new ScreenFrames(c.Theme,(slot,img)=>writes.Add(slot))){
                var sample=ScreenFrames.Example();
                for(int n=0;n<count;n++){
                    var p=c.Pages[n];f.Refresh();writes.Clear();f.Paint(p,sample);
                    Assert(writes.Distinct().Count()==12,"Vollbild");
                    for(int i=0;i<12;i++){
                        using(var raw=new MemoryStream(f.Frame(i)))
                        using(var image=Image.FromStream(raw,true,true)){
                            Assert(image.RawFormat.Guid==ImageFormat.Jpeg.Guid&&image.Width==(i<8?120:200)&&image.Height==(i<8?120:100),"Auflösung");
                        }
                    }
                    Export(f,Path.Combine(path,"Seite-"+(n+1)+".png"));
                    writes.Clear();
                    for(int i=0;i<1000;i++)f.Paint(p,sample);
                    Assert(writes.Count==0,"Unnötig neu gezeichnet");
                    results.Add("OK   Seite "+(n+1)+" mit 12 Bildflächen, 1000 unveränderte Durchläufe ohne weitere Ausgabe");
                    sample.Stats.Fps=140;f.Paint(p,sample);
                    Assert(writes.SequenceEqual(Enumerable.Range(0,8).Where(i=>p.Keys[i]=="fps")),"FPS-Teilbild");
                    sample.Stats.Fps=120;
                }
                var demo=c.Pages.FirstOrDefault(p=>p.HasKey("fps"))??c.Pages[0];
                sample.Song=Song();sample.Muted=true;sample.Sharing=true;sample.ForecastOpen=true;
                sample.Audio[3].Name="ChatGPT";sample.Audio[3].Weekly="Limit 50%";sample.Audio[3].Icon=AudioWindow.IconBytes("chatgpt");
                f.Paint(demo,sample);Export(f,Path.Combine(path,"Varianten.png"));
                sample.TeamsSharing=sample.TeamsMuted=true;sample.Chats="2";sample.Inbox=8;
                sample.VolumeOverlay=true;sample.Deafened=true;
                foreach(var p in c.Pages)f.Paint(p,sample);
                sample.WeatherData=null;sample.Stats=new SensorInfo();sample.Song=new Track();
                foreach(var p in c.Pages)f.Paint(p,sample);
                results.Add("OK   Gezielte Bildwechsel, Wettervorschau, Musikwiedergabe und fehlende Messwerte");
                f.Blank();writes.Clear();f.Paint(demo,sample);
                Assert(writes.Distinct().Count()==12,"Aufwachen");
                results.Add("OK   Teams-Anzeige und Neuaufbau nach Ruhemodus");
            }
            File.WriteAllLines(Path.Combine(log,"Offline.txt"),results,System.Text.Encoding.UTF8);
        }
    }
}
