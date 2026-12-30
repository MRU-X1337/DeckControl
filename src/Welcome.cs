using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;

namespace DeckControl {
    internal static class Welcome {
        static readonly Color Ink=Color.FromArgb(20,27,38),Teal=Color.FromArgb(87,231,207);
        static Button Choice(string text,int x,int width,bool primary){
            var b=new Button{Text=text,Left=x,Top=345,Width=width,Height=46,
                FlatStyle=FlatStyle.Flat,ForeColor=primary?Ink:Color.White,
                BackColor=primary?Teal:Color.FromArgb(31,49,76),UseVisualStyleBackColor=false};
            b.FlatAppearance.BorderSize=0;
            return b;
        }
        static Label Copy(string text,int top,int height,Font font,Color color){
            return new Label{Text=text,Left=34,Top=top,Height=height,Width=630,ForeColor=color,Font=font};
        }
        internal static bool Setup(DeckConfig config,Icon icon){
            if(File.Exists(StoreProfile.Consent)&&!File.Exists(StoreProfile.ConfigFile))StoreProfile.Reset();
            if(File.Exists(StoreProfile.Consent)){
                try{StoreProfile.Load();if(StoreProfile.Personal)return true;}
                catch{MessageBox.Show("Das gespeicherte Profil konnte nicht gelesen werden. Bitte importiere deine lokale Sicherung erneut.","DeckControl");}
            }
            using(var f=new Form{Text="DeckControl",Icon=icon,ClientSize=new Size(694,424),BackColor=Ink,
                StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,
                MaximizeBox=false,AutoScaleMode=AutoScaleMode.Dpi,Font=new Font("Segoe UI",10.5f)})
            using(var title=new Font("Segoe UI",22,FontStyle.Bold))
            using(var bold=new Font("Segoe UI",11,FontStyle.Bold)){
                f.Controls.Add(Copy("DeckControl",30,55,title,Color.White));
                f.Controls.Add(Copy("Lokale Profile für dein Stream Deck +",95,32,bold,Teal));
                f.Controls.Add(Copy("Die Vorschau zeigt alle Seiten mit Beispieldaten. Du kannst sie ohne Gerät, Anmeldung oder Internet ausprobieren.",135,62,f.Font,Color.White));
                f.Controls.Add(Copy("Für die Steuerung benötigst du ein passendes lokales Profil und ein Stream Deck +. Beende die Elgato-App erst für den Gerätetest. Solange sie läuft, wartet DeckControl.",204,86,f.Font,Color.White));
                f.Controls.Add(Copy("Nach der Einrichtung findest du DeckControl neben der Windows-Uhr.",292,42,f.Font,Color.LightSteelBlue));
                var demo=Choice("Vorschau",34,155,false);
                var import=Choice("Lokales Profil laden",203,240,true);
                var exit=Choice("Schließen",509,150,false);
                demo.Click+=delegate{using(var preview=new PreviewWindow(config,icon,0))preview.ShowDialog(f);};
                import.Click+=delegate{if(Import(f)){StoreProfile.Load();f.DialogResult=DialogResult.OK;}};
                exit.DialogResult=DialogResult.Cancel;
                f.Controls.AddRange(new Control[]{demo,import,exit});f.CancelButton=exit;
                return f.ShowDialog()==DialogResult.OK;
            }
        }
        internal static bool Import(IWin32Window owner){
            using(var dialog=new OpenFileDialog{Title="Persönliches DeckControl-Profil auswählen",Filter="DeckControl-Profil (*.dcprofile, *.json)|*.dcprofile;*.json",
                    CheckFileExists=true,RestoreDirectory=true,Multiselect=false}){
                if(dialog.ShowDialog(owner)!=DialogResult.OK)return false;
                try{
                    string path=dialog.FileName;
                    if(path.StartsWith(@"\\",StringComparison.Ordinal)||new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
                        throw new InvalidDataException("Bitte wähle eine lokale Datei auf der Festplatte.");
                    var draft=StoreProfile.Check(path);
                    if(draft.WeatherEnabled){
                        var weather=MessageBox.Show(owner,"Für Wetterdaten werden deine gerundeten Koordinaten an Open-Meteo gesendet. Ohne Freigabe bleibt nur die lokale Uhr aktiv. Wetterabfragen erlauben?",
                            "DeckControl · Wetter",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                        draft.WeatherEnabled=weather==DialogResult.Yes;
                    }
                    string details="Das Profil aktiviert die Steuerung des Stream Deck + und speichert eine verschlüsselte Kopie in deinen lokalen App-Daten.\n\n"+
                        "DeckControl liest bei aktiven Seiten Audiowerte, Medieninformationen, Fenstertitel, Status und Zähler für Teams, Discord und Outlook sowie Hardwarewerte. Standardmäßig startet sie keine zusätzlichen Helfer. Sie liest verfügbare Sensorwerte und bedient erkannte Teams- und Discord-Schaltflächen über Windows. Freigabe und Mikrofon werden nur auf Tastendruck bedient. Die Auswahl der Quelle bleibt bei dir.\n\n"+
                        (draft.WeatherEnabled?"Wetterdaten von Open-Meteo (CC BY 4.0, open-meteo.com). ":"Wetterabfragen sind deaktiviert. ")+
                        (draft.Display!=null?"Bildschirmtasten können die Windows-Monitoranordnung dauerhaft ändern. ":"")+
                        (draft.Website!=null?"\nWeb-Taste öffnet "+draft.Website:"")+
                        (draft.CameraPath!=null?"\nKamera-Taste startet "+draft.CameraPath:"")+
                        "\n"+
                        (draft.Codex?" Bei aktivem Codex wird nach einer sichtbaren Anzeige für das Wochenlimit gesucht. Die direkte Abfrage per Codex-Helfer ist separat zuschaltbar.":"")+
                        "\n\nOptionale Helfer kannst du später einzeln im Menü zulassen. Beim Import wird die Auswahl zurückgesetzt.\n\nDieses Profil laden und die Steuerung aktivieren?";
                    if(MessageBox.Show(owner,details,"DeckControl · Persönliches Profil",MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
                    StoreProfile.Import(draft);return true;
                }catch(Exception e){MessageBox.Show(owner,"Das Profil konnte nicht geladen werden. "+e.Message,"DeckControl");return false;}
            }
        }
    }
}
