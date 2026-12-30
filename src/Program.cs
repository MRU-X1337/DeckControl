using System;
using System.IO;
using System.Drawing;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
[assembly: AssemblyTitle("DeckControl")]
[assembly: AssemblyProduct("DeckControl")]
[assembly: AssemblyDescription("Lokale Steuerung für Stream Deck +")]
[assembly: AssemblyVersion("2.2.0.0")]
[assembly: AssemblyFileVersion("2.2.0.0")]
[assembly: AssemblyInformationalVersion("2.2.0.0")]

namespace DeckControl {
    internal static class Program {
        [STAThread]
        static int Main(string[] args){
            // Deliberately separate offline paths from discovery, hotkeys and all services.
            bool test=args.Length==1&&args[0]=="--selftest";
            bool preview=args.Length==1&&args[0]=="--preview";
            bool background=args.Length==1&&args[0]=="--background";
            if(args.Length>0&&!test&&!preview&&!background)return 2;
            try{
                var config=DeckConfig.Read();
                if(test){Offline.Check(config);return 0;}
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using(var ico=(Icon)SystemIcons.Application.Clone()){
                    if(preview){
                        using(var window=new PreviewWindow(config,ico,config.StartPage-1))Application.Run(window);
                        return 0;
                    }
                    using(var id=WindowsIdentity.GetCurrent()){
                        if(new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)){
                            MessageBox.Show("Bitte starte DeckControl mit normalen Benutzerrechten.","DeckControl");
                            return 3;
                        }
                    }
                    bool first;
                    using(var instance=new Mutex(true,@"Local\DeckControl.StreamDeckPlus.1",out first)){
                        if(!first){
                            if(!background)MessageBox.Show("DeckControl läuft bereits. Du findest das Symbol neben der Uhr.","DeckControl");
                            return 0;
                        }
                        if(!Welcome.Setup(config,ico))return 0;
                        config=StoreProfile.User.Layout;
                        using(var tray=new ControlTray(config,ico,background))Application.Run(tray);
                    }
                }
                return 0;
            }catch(Exception e){
                if(test){
                    try{File.WriteAllText(Path.Combine(StoreProfile.Data,"checks","Fehler.txt"),e.ToString());}catch{}
                }else if(!background)MessageBox.Show(e.Message,"DeckControl",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    internal sealed class ControlTray : ApplicationContext {
        bool closed;
        readonly Engine controller;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu=new ContextMenuStrip();
        readonly ToolStripMenuItem status,link,notice;
        readonly ToolStripMenuItem[] pages;
        readonly DeckConfig config;
        readonly Icon icon;
        PreviewWindow preview;
        ToolStripMenuItem Label(){
            var item=new ToolStripMenuItem{Enabled=false};
            menu.Items.Add(item);
            return item;
        }
        void AddHelper(ToolStripMenuItem menuItem,string label,Helper flag){
            var item=new ToolStripMenuItem(label){Tag=flag};
            item.Click+=delegate{
                Helper next=flag==Helper.None?Helper.None:HelperOptions.Selected^flag;
                if((next&flag)!=0&&MessageBox.Show(
                    "Ab dem nächsten Start darf DeckControl bei Bedarf ein zusätzliches Programm starten.\n\n"+label+"\n\nDiesen Helfer zulassen?",
                    "DeckControl · Optionale Helfer",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                try{
                    HelperOptions.Save(next);
                    if(next!=HelperOptions.Active)tray.ShowBalloonTip(4500,"DeckControl",
                        "Die Auswahl gilt ab dem nächsten Start von DeckControl.",ToolTipIcon.Info);
                }catch{MessageBox.Show("Die Auswahl konnte nicht gespeichert werden.","DeckControl");}
            };
            menuItem.DropDownItems.Add(item);
        }
        void AddHelperMenu(){
            var item=new ToolStripMenuItem("Optionale Helfer ab nächstem Start");
            AddHelper(item,"Keine zusätzlichen Helfer",Helper.None);
            item.DropDownItems.Add(new ToolStripSeparator());
            if(!String.IsNullOrEmpty(StoreProfile.PresentMon))AddHelper(item,"FPS · PresentMon",Helper.PresentMon);
            AddHelper(item,"GPU-Ersatzwerte · nvidia-smi",Helper.Nvidia);
            if(StoreProfile.AllowQuota)AddHelper(item,"Wochenlimit · Codex-Schnittstelle",Helper.Codex);
            item.DropDownOpening+=delegate{
                foreach(ToolStripItem v in item.DropDownItems){
                    var option=v as ToolStripMenuItem;
                    if(option==null)continue;
                    var flag=(Helper)option.Tag;
                    option.Checked=flag==Helper.None?HelperOptions.Selected==Helper.None:(HelperOptions.Selected&flag)!=0;
                }
            };
            menu.Items.Add(item);
        }
        internal ControlTray(DeckConfig c,Icon ico,bool background){
            config=c;icon=ico;
            controller=new Engine(c);
            status=Label();link=Label();notice=Label();
            menu.Items.Add(new ToolStripSeparator());
            pages=new ToolStripMenuItem[c.Pages.Length];
            for(int i=0;i<pages.Length;++i){
                int n=i;
                pages[i]=new ToolStripMenuItem((i+1)+"   "+c.Pages[i].Name,null,delegate{controller.Go(n);});
                menu.Items.Add(pages[i]);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Vorschau mit Beispieldaten",null,delegate{OpenPreview();});
            var startup=new ToolStripMenuItem("Bei Windows-Anmeldung starten");
            startup.Click+=delegate{Login.Toggle(startup,controller.Connected);};
            menu.Items.Add(startup);
            AddHelperMenu();
            menu.Items.Add("Profil wechseln oder entfernen …",null,delegate{
                var answer=MessageBox.Show("Ja lädt eine andere lokale Profildatei. Nein entfernt die Profilkopie aus der App und beendet die Steuerung. Die ursprüngliche Profildatei bleibt erhalten.","DeckControl",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button3);
                if(answer==DialogResult.Yes){
                    if(!Welcome.Import(null))return;
                    MessageBox.Show("Das neue Profil ist gespeichert. Bitte öffne DeckControl erneut.","DeckControl");ExitThread();
                }else if(answer==DialogResult.No){
                    Login.StopIfEnabled();StoreProfile.Reset();ExitThread();
                }
            });
            menu.Items.Add("DeckControl beenden",null,delegate{ExitThread();});
            menu.Opening+=delegate{
                status.Text=controller.Status+(HelperOptions.Active==Helper.None?" · Einzelbetrieb":" · Helfer zugelassen")+
                    (HelperOptions.Selected!=HelperOptions.Active?" · Neustart ausstehend":"");
                try{Login.Refresh(startup);startup.Enabled=startup.Enabled&&(startup.Checked||controller.Connected);}
                catch{startup.Enabled=false;}
                link.Text=controller.DiscordStatus;link.Visible=link.Text.Length>0;
                notice.Text=controller.Notice;notice.Visible=notice.Text.Length>0;
                for(int i=0;i<pages.Length;++i)pages[i].Checked=controller.Current==i;
            };
            tray=new NotifyIcon{Icon=ico,Text="DeckControl",Visible=true,ContextMenuStrip=menu};
            tray.DoubleClick+=delegate{OpenPreview();};
            Microsoft.Win32.SystemEvents.SessionSwitch+=OnSwitch;
            Login.Prepare(startup);
            controller.Start();
            if(!background)tray.ShowBalloonTip(4500,"DeckControl","Rechtsklick für Status und Seiten. Solange Elgato Stream Deck läuft, wartet DeckControl.",ToolTipIcon.Info);
        }
        void OnSwitch(object source,Microsoft.Win32.SessionSwitchEventArgs e){
            var reason=e.Reason;
            if(reason==Microsoft.Win32.SessionSwitchReason.SessionLock||
               reason==Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect||
               reason==Microsoft.Win32.SessionSwitchReason.RemoteConnect||
               reason==Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
                controller.SessionLock(true);
            else if(reason==Microsoft.Win32.SessionSwitchReason.SessionUnlock||reason==Microsoft.Win32.SessionSwitchReason.ConsoleConnect)
                controller.SessionLock(false);
        }
        void OpenPreview(){
            if(preview==null||preview.IsDisposed)preview=new PreviewWindow(config,icon,controller.Current);
            if(preview.WindowState==FormWindowState.Minimized)preview.WindowState=FormWindowState.Normal;
            preview.Show();preview.Activate();
        }
        protected override void Dispose(bool disposing){
            if(disposing&&!closed){
                closed=true;
                Microsoft.Win32.SystemEvents.SessionSwitch-=OnSwitch;
                tray.Visible=false;tray.Dispose();menu.Dispose();
                if(preview!=null&&!preview.IsDisposed)preview.Dispose();
                controller.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class PreviewWindow : Form {
        bool closed;
        readonly DeckConfig config;
        readonly ScreenFrames frames;
        readonly PictureBox picture=new PictureBox();
        readonly Label title=new Label();
        readonly View view=ScreenFrames.Example();
        int page;
        internal PreviewWindow(DeckConfig c,Icon icon,int index){
            config=c;page=index;frames=new ScreenFrames(c.Theme,null);
            Text="DeckControl  ·  Vorschau mit Beispieldaten";Icon=icon;
            BackColor=Color.FromArgb(29,31,34);ForeColor=Color.White;
            Font=SystemFonts.MessageBoxFont;StartPosition=FormStartPosition.CenterScreen;
            AutoScaleMode=AutoScaleMode.None;ClientSize=new Size(868,576);MinimumSize=new Size(660,500);
            title.Dock=DockStyle.Top;title.Height=54;title.TextAlign=ContentAlignment.MiddleCenter;
            title.Font=new Font("Segoe UI Semibold",14,FontStyle.Regular);
            picture.Dock=DockStyle.Fill;picture.SizeMode=PictureBoxSizeMode.Zoom;
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=52,Padding=new Padding(24,2,0,0)};
            buttons.Controls.Add(Button("‹   Zurück",delegate{Navigate(-1);}));
            buttons.Controls.Add(Button("Weiter   ›",delegate{Navigate(1);}));
            buttons.Controls.Add(Button("Spotify",delegate{view.Song=view.Song.Running?new Track():Offline.Song();ShowPage();}));
            buttons.Controls.Add(Button("Teams",delegate{view.TeamsMuted=!view.TeamsMuted;view.TeamsSharing=!view.TeamsSharing;ShowPage();}));
            buttons.Controls.Add(Button("Wetter",delegate{view.ForecastOpen=!view.ForecastOpen;ShowPage();}));
            buttons.Controls.Add(Button("Discord",delegate{view.Muted=!view.Muted;view.Deafened=view.Sharing=view.Muted;ShowPage();}));
            Controls.Add(picture);Controls.Add(title);Controls.Add(buttons);
            KeyPreview=true;
            KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Left)Navigate(-1);else if(e.KeyCode==Keys.Right)Navigate(1);else if(e.KeyCode==Keys.Escape)Close();};
            ShowPage();
        }
        static Button Button(string label,EventHandler click){
            var b=new Button{Text=label,Width=114,Height=34,BackColor=Color.FromArgb(47,54,67),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
            b.FlatAppearance.BorderSize=0;b.Click+=click;return b;
        }
        void Navigate(int delta){page=(page+config.Pages.Length+delta)%config.Pages.Length;ShowPage();}
        void ShowPage(){
            var p=config.Pages[page];title.Text=(page+1)+" / "+config.Pages.Length+"     "+p.Name;
            frames.Paint(p,view);
            var old=picture.Image;picture.Image=frames.Preview();if(old!=null)old.Dispose();
        }
        protected override void Dispose(bool disposing){
            if(disposing&&!closed){
                closed=true;
                var old=picture.Image;picture.Image=null;if(old!=null)old.Dispose();
                frames.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
