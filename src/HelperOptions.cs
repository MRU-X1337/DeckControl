using System;
using System.IO;
using System.Security.Cryptography;

namespace DeckControl {
    // Desktop app launches requested by a physical button are independent of these
    // background workers. Imported JSON cannot opt a user into any of the workers.
    [Flags] internal enum Helper : byte { None=0, PresentMon=4, Nvidia=8, Codex=16 }
    internal static class HelperOptions {
        const Helper All=Helper.PresentMon|Helper.Nvidia|Helper.Codex;
        static readonly byte[] purpose=System.Text.Encoding.ASCII.GetBytes("DeckControl.local.helpers.v1");
        static string FileName {get{return Path.Combine(StoreProfile.Data,"helpers.dat");}}
        internal static Helper Active {get;private set;}
        internal static Helper Selected {get;private set;}
        internal static Helper Decode(byte[] payload){
            if(payload==null||payload.Length!=2||payload[0]!=1||(payload[1]&~(byte)All)!=0)return Helper.None;
            return (Helper)payload[1];
        }
        internal static bool Allows(Helper choice){
            return StoreProfile.Personal&&choice!=Helper.None&&(Active&choice)==choice;
        }
        internal static void Load(){
            Active=Selected=Helper.None;
            if(!StoreProfile.Personal)return;
            try{
                var f=new FileInfo(FileName);
                if(f.Exists&&f.Length>0&&f.Length<=4096)
                    Active=Selected=Decode(ProtectedData.Unprotect(File.ReadAllBytes(f.FullName),purpose,DataProtectionScope.CurrentUser));
            }catch{Active=Selected=Helper.None;}
        }
        // Never change a live adapter while a meeting or ETW session might be active.
        internal static void Save(Helper value){
            if((value&~All)!=0)throw new ArgumentOutOfRangeException("value");
            if(value==Helper.None){
                if(File.Exists(FileName))File.Delete(FileName);
            }else{
                if(!StoreProfile.Personal)throw new InvalidOperationException();
                string temp=FileName+".tmp";
                var bytes=ProtectedData.Protect(new byte[]{1,(byte)value},purpose,DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temp,bytes);
                if(File.Exists(FileName))File.Replace(temp,FileName,null);
                else File.Move(temp,FileName);
            }
            Selected=value;
        }
    }
}
