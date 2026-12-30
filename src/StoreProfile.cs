using System;
using System.IO;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Linq;

namespace DeckControl {
    internal sealed class SettingsFile {
        public int Format {get;set;}
        public DeckConfig Layout {get;set;}
        public DisplaySettings Display {get;set;}
        public bool WeatherEnabled {get;set;}
        public double? Latitude {get;set;}
        public double? Longitude {get;set;}
        public int FineUntil {get;set;}
        public int VolumeStep {get;set;}
        public string Website {get;set;}
        public string CameraApp {get;set;}
        public string PresentMon {get;set;}
        public bool Codex {get;set;}
        public Dictionary<string,string> Pictures {get;set;}
        internal string CameraPath {
            get {
                if(CameraApp==null)return null;
                if(!Regex.IsMatch(CameraApp,@"\A[A-Za-z][A-Za-z0-9_-]{1,39}\z"))
                    throw new InvalidDataException("Ungültige Kamera-App.");
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                    "Programs",CameraApp,CameraApp+".exe");
            }
        }
    }

    internal static class StoreProfile {
        const int Limit=1600000;
        static readonly string data=Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"DeckControl","Portable");
        internal static string Data {get{return data;}}
        internal static string ConfigFile {get{return Path.Combine(Data,"profil.dat");}}
        internal static string Consent {get{return Path.Combine(Data,"aktiviert");}}
        internal static SettingsFile User {get;private set;}
        internal static bool Personal {get{return User!=null;}}
        internal static bool ExternalHelpers { get{return HelperOptions.Allows(Helper.PresentMon);} }
        internal static bool NvidiaFallback { get{return HelperOptions.Allows(Helper.Nvidia);} }
        internal static bool AllowQuota {get{return Personal&&User.Codex;}}
        internal static string WeatherLocation {
            get {
                if(!Personal||!User.WeatherEnabled)return null;
                return "latitude="+User.Latitude.Value.ToString("F2",CultureInfo.InvariantCulture)+
                    "&longitude="+User.Longitude.Value.ToString("F2",CultureInfo.InvariantCulture);
            }
        }
        internal static string PresentMon { get{return Personal?User.PresentMon:null;} }
        internal static void Reset(){
            HelperOptions.Save(Helper.None);
            foreach(string name in new[]{"aktiviert","profil.dat","profil.tmp","helpers.dat.tmp","page.txt","discord-preset.txt","teams-preset.txt"}){
                string file=Path.Combine(Data,name);
                if(File.Exists(file))File.Delete(file);
            }
        }
        static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=Limit,RecursionLimit=14};}
        internal static SettingsFile Parse(string text,Dictionary<string,byte[]> packed=null){
            if(text==null||text.Length>Limit)throw new InvalidDataException("Profilgröße");
            var p=Json().Deserialize<SettingsFile>(text);
            if(p==null||p.Format!=2)throw new InvalidDataException("Profilformat 2 erforderlich.");
            DeckConfig.Validate(p.Layout);
            if(p.Display!=null)p.Display.Validate();
            if(p.WeatherEnabled&&(!(p.Latitude>=-90&&p.Latitude<=90&&p.Longitude>=-180&&p.Longitude<=180)
                ||!p.Layout.Pages.Any(page=>page.HasWeather)))throw new InvalidDataException("Wetterangaben prüfen.");
            if(p.VolumeStep==0)p.VolumeStep=2;
            if(p.FineUntil<0||p.FineUntil>100||p.VolumeStep<1||p.VolumeStep>20)
                throw new InvalidDataException("Lautstärkeschritte prüfen.");
            Uri uri;
            if(p.Website!=null && (!Regex.IsMatch(p.Website,@"\Ahttps://[a-zA-Z0-9.-]+(/[a-zA-Z0-9._/-]*)?\z")||
                p.Website.Length>300||!Uri.TryCreate(p.Website,UriKind.Absolute,out uri)||
                uri.HostNameType!=UriHostNameType.Dns||uri.IsLoopback||!uri.Host.Contains(".")))
                throw new InvalidDataException("Web-Taste benötigt eine HTTPS-Adresse ohne Anmeldedaten oder Parameter.");
            string cameraPath=p.CameraPath;
            foreach(var page in p.Layout.Pages)foreach(var k in page.Keys){
                if(k=="web"&&p.Website==null||k=="camera"&&cameraPath==null)
                    throw new InvalidDataException("Tastenziel fehlt.");
                if((k=="tv"||k.StartsWith("monitor",StringComparison.Ordinal)) &&
                   (p.Display==null||k!="tv"&&k[k.Length-1]-'0'>=p.Display.HdmiSlot))
                    throw new InvalidDataException("Anzeigeprofil fehlt.");
            }
            if(!String.IsNullOrEmpty(p.PresentMon)){
                if(!Regex.IsMatch(p.PresentMon,@"\A[A-Za-z]:\\[^:]*\\PresentMon-2\.6\.1-x64\.exe\z")||
                   !String.Equals(Path.GetFullPath(p.PresentMon),p.PresentMon,StringComparison.OrdinalIgnoreCase)||
                   new DriveInfo(p.PresentMon.Substring(0,3)).DriveType!=DriveType.Fixed)
                    throw new InvalidDataException("Ungültiger lokaler PresentMon-Pfad.");
            }
            if(p.Pictures==null)p.Pictures=new Dictionary<string,string>();
            if(p.Pictures.Count>80)throw new InvalidDataException("Zu viele Grafiken.");
            foreach(var pair in p.Pictures){
                if(!Regex.IsMatch(pair.Key,@"\A(apps|keys|dials|weather|backgrounds|sensors)/[A-Za-z0-9_-]{1,64}\.png\z"))
                    throw new InvalidDataException("Unbekannte Grafik.");
                var bytes=Convert.FromBase64String(pair.Value);
                if(bytes.Length<32||bytes.Length>200000||BitConverter.ToUInt64(bytes,0)!=0x0A1A0A0D474E5089UL||
                   bytes[16]!=0||bytes[17]!=0||bytes[18]>3||bytes[20]!=0||bytes[21]!=0||bytes[22]>3)
                    throw new InvalidDataException("Ungültige PNG-Grafik.");
                using(var input=new MemoryStream(bytes))using(var img=Image.FromStream(input,false,true)){
                    if(img.Width<1||img.Width>1024||img.Height<1||img.Height>1024)throw new InvalidDataException();
                }
                if(packed!=null)packed.Add(pair.Key,bytes);
            }
            return p;
        }
        static string ReadProtected(string path){
            if(new FileInfo(path).Length>Limit*4+65536)throw new InvalidDataException("Profil zu groß.");
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser));
        }
        internal static SettingsFile Check(string path){
            if(String.Equals(Path.GetExtension(path),".dcprofile",StringComparison.OrdinalIgnoreCase))
                return Parse(ReadProtected(path));
            if(new FileInfo(path).Length>Limit)throw new InvalidDataException("Profil zu groß.");
            return Parse(File.ReadAllText(path,Encoding.UTF8));
        }
        internal static void Import(SettingsFile value){
            Directory.CreateDirectory(Data);
            HelperOptions.Save(Helper.None);
            var contents=ProtectedData.Protect(Encoding.UTF8.GetBytes(Json().Serialize(value)),null,DataProtectionScope.CurrentUser);
            string temp=Path.Combine(Data,"profil.tmp");
            File.WriteAllBytes(temp,contents);
            if(File.Exists(ConfigFile))File.Replace(temp,ConfigFile,null);else File.Move(temp,ConfigFile);
            File.WriteAllText(Consent,"local");
        }
        static Dictionary<string,byte[]> pictures;
        internal static void Load(){
            User=null;pictures=null;
            if(!File.Exists(ConfigFile)||!File.Exists(Consent))return;
            var packed=new Dictionary<string,byte[]>(StringComparer.Ordinal);
            var profile=Parse(ReadProtected(ConfigFile),packed);
            profile.Pictures=null;
            pictures=packed;User=profile;
            AudioWindow.ResetLogos();
            HelperOptions.Load();
        }
        internal static byte[] LocalGraphic(string relative){
            byte[] png;
            return Personal && pictures.TryGetValue(relative,out png) ? png : null;
        }
        internal static byte[] Graphic(string relative){
            byte[] png;
            relative=relative.Replace('\\','/');
            if(Personal&&pictures.TryGetValue(relative,out png))return png;
            return DefaultArt.Png(relative);
        }
    }
}
