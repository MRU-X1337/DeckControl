using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace DeckControl {
    internal sealed class InputGate {
        int keys,dials;
        long wake=-1;
        public void Clear(){keys=dials=0;}
        public bool Accept(long report,bool sleeping){
            if(sleeping){Clear();wake=report;return false;}
            return report!=wake;
        }
        public bool Edge(int i,bool down,bool dial){
            int mask=1<<i,old=dial?dials:keys;
            if(((old&mask)!=0)==down)return false;
            if(dial)dials^=mask;else keys^=mask;
            return true;
        }
    }

    // Only the local, unlocked console may route physical button presses.
    internal static class ConsoleSession {
        [DllImport("kernel32.dll")]static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("user32.dll")]static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
        [DllImport("user32.dll")]static extern bool CloseDesktop(IntPtr h);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool GetUserObjectInformationW(IntPtr handle,int index,StringBuilder buffer,uint length,out uint needed);
        static readonly uint session=OwnSession();
        static uint OwnSession(){using(var p=Process.GetCurrentProcess())return (uint)p.SessionId;}
        internal static bool Local(){
            if(WTSGetActiveConsoleSessionId()!=session)return false;
            IntPtr h=OpenInputDesktop(0,false,1);
            if(h==IntPtr.Zero)return false;
            try{
                uint needed;
                var name=new StringBuilder(128);
                return GetUserObjectInformationW(h,2,name,256,out needed)&&String.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
            }finally{CloseDesktop(h);}
        }
    }
}
