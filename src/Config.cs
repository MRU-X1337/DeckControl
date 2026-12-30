using System;
using System.IO;
using System.Drawing;
using System.Web.Script.Serialization;
using System.Text;
using System.Collections.Generic;
using System.Linq;
namespace DeckControl {
    internal class Page {
        public string Name {get;set;}
        public string[] Keys {get;set;}
        public string[] Dials {get;set;}
        internal bool HasKey(string name){return Array.IndexOf(Keys,name)>=0;}
        internal bool HasDial(string name){return Array.IndexOf(Dials,name)>=0;}
        internal bool HasWeather {get{return HasKey("weather");}}
        internal bool HasMetrics {get{return HasKey("cpu")||HasKey("gpu")||HasKey("ram")||HasKey("fps");}}
        internal bool HasDiscord {get{return HasKey("share")||HasKey("mute");}}
        internal bool HasTeams {get{return HasKey("teamsmute")||HasKey("teamsshare");}}
        internal bool HasAudio {get{return Array.Exists(Dials,d=>d.Length>0);}}
    }
    internal class DeckConfig {
        internal static readonly string[] Roles={"master","spotify","discord","focus","teams"};
        static readonly string[] Actions={"","tv","monitor1","monitor2","monitor3","cpu","gpu","ram","fps","weather","spotify","mute","share","outlook","teams","windowsapp","onenote","teamsmute","teamsshare","web","camera"};
        public Page[] Pages {get;set;}
        public int StartPage {get;set;}
        public string Background {get;set;}
        public bool RememberPage {get;set;}
        public int SleepMinutes {get;set;}
        
        internal Color Theme;
        internal static string Root {get{return AppDomain.CurrentDomain.BaseDirectory;}}
        internal static string StateFile {get{return Path.Combine(StoreProfile.Data,"page.txt");}}
        internal static DeckConfig Read(){return StoreProfile.Check(Path.Combine(Root,"example.json")).Layout;}
        internal static DeckConfig Parse(string body){
            return Validate(new JavaScriptSerializer().Deserialize<DeckConfig>(body));
        }
        internal static DeckConfig Validate(DeckConfig c){
            if(c==null||c.Pages==null||c.Pages.Length==0||c.Pages.Length>64||c.StartPage<1||c.StartPage>c.Pages.Length)
                throw new InvalidDataException("Bitte die Seiten und StartPage im Profil prüfen.");
            if(!System.Text.RegularExpressions.Regex.IsMatch(c.Background??"","^#[A-Fa-f0-9]{6}$"))throw new InvalidDataException("Background muss eine RGB-Farbe in Hex sein.");
            if(c.SleepMinutes<0||c.SleepMinutes>1440)throw new InvalidDataException("SleepMinutes muss zwischen 0 und 1440 liegen.");
            c.Theme=ColorTranslator.FromHtml(c.Background);
            foreach(var p in c.Pages){
                if(p==null||String.IsNullOrWhiteSpace(p.Name)||p.Keys==null||p.Keys.Length!=8||p.Dials==null||p.Dials.Length!=4)
                    throw new InvalidDataException("Jede Seite benötigt einen Namen, acht Tasten und vier Regler.");
                if(p.Name.Length>60||p.Name.Any(Char.IsControl)||p.HasDiscord&&p.HasTeams)
                    throw new InvalidDataException("Seitennamen prüfen und die Tasten von Discord und Teams auf getrennte Seiten legen.");
                if(p.Keys.Any(k=>k==null||!Actions.Contains(k))||p.Dials.Any(d=>d==null||(d!=""&&!Roles.Contains(d))))
                    throw new InvalidDataException("Unbekannte Aktion auf Seite "+p.Name+".");
            }
            return c;
        }
        internal int FirstPage(){
            int n;
            try{if(RememberPage&&File.Exists(StateFile)&&int.TryParse(File.ReadAllText(StateFile),out n)&&n>=1&&n<=Pages.Length)return n-1;}catch{}
            return StartPage-1;
        }
        internal void Save(int n){
            if(!RememberPage||n<0||n>=Pages.Length)return;
            try{Directory.CreateDirectory(Path.GetDirectoryName(StateFile));File.WriteAllText(StateFile,(n+1).ToString());}catch{}
        }
        internal int SwipeTarget(int page,int x,int y,int endX,int endY){
            int d=endX-x;
            if(Math.Abs(d)<55||Math.Abs(endY-y)>Math.Abs(d))return page;
            return (page+(d<0?1:-1)+Pages.Length)%Pages.Length;
        }
    }
}
