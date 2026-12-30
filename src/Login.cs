using System;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeckControl {
    // Explicit, per-user opt-in. Never replace or delete another launch command.
    internal static class Login {
        const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Value="DeckControl.Portable";
        static string Command { get{return "\""+Application.ExecutablePath+"\" --background";} }
        static string Read(){
            using(var key=Registry.CurrentUser.OpenSubKey(Run,false))
                return key==null?null:key.GetValue(Value,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        internal static void Prepare(ToolStripMenuItem option){
            try{Refresh(option);}catch{option.Enabled=false;}
        }
        internal static void Refresh(ToolStripMenuItem option){
            var value=Read();
            option.Checked=value==Command;
            option.Enabled=value==null||option.Checked;
        }
        internal static void Toggle(ToolStripMenuItem option,bool connected){
            try{
                if(Read()==Command)StopIfEnabled();
                else if(connected&&Read()==null&&MessageBox.Show(
                    "DeckControl bei der Windows-Anmeldung für dein Konto starten? Die Einstellung für Elgato bleibt unverändert.",
                    "DeckControl",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes){
                    using(var key=Registry.CurrentUser.CreateSubKey(Run)){
                        if(key.GetValue(Value)==null)key.SetValue(Value,Command,RegistryValueKind.String);
                    }
                }
                Refresh(option);
            }catch{MessageBox.Show("Windows konnte die Autostart-Einstellung nicht ändern.","DeckControl");}
        }
        internal static void StopIfEnabled(){
            if(Read()!=Command)return;
            using(var key=Registry.CurrentUser.OpenSubKey(Run,true)){
                if(key!=null&&Command.Equals(key.GetValue(Value)))key.DeleteValue(Value,false);
            }
        }
    }
}
