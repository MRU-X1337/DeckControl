using System;
using System.IO;
using System.Diagnostics;
using System.Web.Script.Serialization;

namespace DeckControl {
    internal static class ProfileTests {
        static void Expect(bool yes){if(!yes)throw new InvalidDataException("Profile test failed");}
        static void Reject(SettingsFile value){
            try {StoreProfile.Parse(new JavaScriptSerializer().Serialize(value));}
            catch(InvalidDataException){return;}
            throw new InvalidDataException("Invalid profile accepted.");
        }
        internal static void Check(DeckConfig demo){
            Expect(!StoreProfile.Personal&&StoreProfile.WeatherLocation==null);
            Expect(HelperOptions.Active==Helper.None);
            var p=new SettingsFile{Format=2,Layout=demo,WeatherEnabled=true};
            Reject(p);
            p.WeatherEnabled=false;
            p.Website="file:///test";Reject(p);
            p.Website="https://user@example.com/";Reject(p);
            p.Website=null;p.CameraApp="../test";Reject(p);
            p.CameraApp=null;p.Display=new DisplaySettings();Reject(p);
            p.Display=null;p.Pictures=new System.Collections.Generic.Dictionary<string,string>{{"keys/../file.png",""}};Reject(p);
            var hold=new FrameDisplay();
            long hz=Stopwatch.Frequency,t=hz*10;
            Expect(double.IsNaN(hold.Display(double.NaN,t,0)));
            Expect(hold.Display(45,t,t)==45);
            Expect(hold.Display(double.NaN,t+4*hz,t+4*hz)==45);
            Expect(double.IsNaN(hold.Display(double.NaN,t+5*hz,0)));
            Expect(hold.Display(hold.PreferGame(60,t,t),t,t)==60);
            Expect(hold.PreferGame(double.NaN,0,t+hz)==60);
            Expect(double.IsNaN(hold.PreferGame(double.NaN,0,t+3*hz)));
            Expect(hold.Display(double.NaN,t+3*hz,0)==60);
            Expect(hold.Display(12,t+4*hz,t+4*hz)==12);
            hold.Clear();
            Expect(double.IsNaN(hold.Display(double.NaN,t+4*hz,0)));
            for(int i=0;i<800;i++){
                long now=t+i*hz/8;
                double next=i%32==0?45:i%32==16?61:double.NaN;
                Expect(hold.Display(next,now,now)==(i%32<16?45:61));
            }
        }
    }
}
