using System;
using System.Diagnostics;
using System.IO;

namespace DeckControl {
    internal static class AudioApps {
        internal static string Query(int route,int amount,bool toggle,AudioWindow active) {
            if(route==1)return SpotifySlider.Query(amount,toggle,active==null?IntPtr.Zero:active.FocusHandle);
            return TeamsAudio.Query(amount,toggle,route==2,active);
        }
        internal static bool SpotifyRunning() {
            var processes=Process.GetProcessesByName("Spotify");
            try{
                int local;
                using(var current=Process.GetCurrentProcess())local=current.SessionId;
                foreach(var p in processes) {
                    try{ if(p.SessionId==local)return true; }
                    catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                }
                return false;
            }finally{foreach(var p in processes)p.Dispose();}
        }
        internal static bool Closed(int route) {
            if(route==1)return !SpotifyRunning();
            return (route==2 || route==4) && TeamsAudio.IsClosed(route==2);
        }
        static bool Open(string path,string args) {
            try{
                using(Process p=Process.Start(new ProcessStartInfo(path,args){UseShellExecute=false}))
                    return p!=null;
            }catch(Exception){return false;}
        }
        internal static bool Launch(int route) {
            string app;
            switch(route) {
                case 1:app="SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify";break;
                case 2:
                    if(AudioWindow.RestoreDiscord())return true;
                    string discord=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Discord","Discord.exe");
                    if(File.Exists(discord) && Open(discord,""))return true;
                    app="com.squirrel.Discord.Discord";break;
                case 4:app="MSTeams_8wekyb3d8bbwe!MSTeams";break;
                default:return false;
            }
            return Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                @"shell:AppsFolder\"+app);
        }
    }
}
