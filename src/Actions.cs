using System;
using System.IO;
using System.Diagnostics;
using System.Threading;

namespace DeckControl {
    internal static class Shortcuts {
        internal static ProcessStartInfo Target(string role) {
            var office=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Microsoft Office\root\Office16");
            string path, args="";
            switch(role){
                case "outlook":path=Path.Combine(office,"OUTLOOK.EXE");break;
                case "onenote":path=Path.Combine(office,"ONENOTE.EXE");break;
                case "camera":path=StoreProfile.User.CameraPath;break;
                case "teams":case "windowsapp":
                    path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                    args=@"shell:AppsFolder\"+(role=="teams"?"MSTeams_8wekyb3d8bbwe!MSTeams":"MicrosoftCorporationII.Windows365_8wekyb3d8bbwe!Windows365");
                    break;
                case "web":return new ProcessStartInfo(StoreProfile.User.Website){UseShellExecute=true};
                default:throw new ArgumentException("Aktion");
            }
            return new ProcessStartInfo(path,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)};
        }
        internal static void Open(string role) {using(var process=Process.Start(Target(role))){}}
    }
    // Read each source independently. A stalled COM call cannot delay the
    // audio mixer or the other counter, nor spawn additional read requests.
    internal sealed class OfficeCounters {
        internal volatile int Inbox=-1;
        internal volatile string Chats="";
        readonly object gate=new object();
        int generation,readingChat,readingMail;
        long mailDue,chatDue;
        internal void Reset(){
            lock(gate){generation++; Inbox=-1; Chats=""; mailDue=chatDue=0;}
        }
        void PublishMail(int stamp,int count){
            // Reset can run between a worker's return and its publication.
            // Keep the generation check and the assignment indivisible.
            lock(gate){
                if(stamp!=generation)return;
                Inbox=count;
            }
        }
        void PublishChat(int stamp,string value){
            // Preserve a capped taskbar value such as 99+ as one immutable display value.
            lock(gate){
                if(stamp!=generation)return;
                Chats=System.Text.RegularExpressions.Regex.IsMatch(value??"",@"\A[1-9][0-9]{0,3}\+?\z")?value:"";
            }
        }
        internal void Poll(long now,bool mail,bool chat){
            int stamp=Volatile.Read(ref generation);
            if(chat&&now>=chatDue&&Interlocked.CompareExchange(ref readingChat,1,0)==0){
                chatDue=now+2000;
                ThreadPool.QueueUserWorkItem(_=>{
                    try{
                        PublishChat(stamp,TeamsBadge.Read());
                    } catch {PublishChat(stamp,null);} finally {Volatile.Write(ref readingChat,0);}
                });
            }
            if(mail&&now>=mailDue&&Interlocked.CompareExchange(ref readingMail,1,0)==0){
                mailDue=now+15000;
                var worker=new Thread(()=>{
                    try{
                        PublishMail(stamp,InboxKey.Unread());
                    } catch {PublishMail(stamp,-1);} finally {Volatile.Write(ref readingMail,0);}
                }){IsBackground=true,Name="Posteingang"};
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
        }
    }
}
