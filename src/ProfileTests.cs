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
            Expect(double.IsNaN(hold.Sparse(double.NaN,t,0,4*hz)));
            Expect(hold.Sparse(45,t,t,4*hz)==45);
            Expect(hold.Sparse(double.NaN,t+3*hz,t+3*hz,4*hz)==45);
            Expect(double.IsNaN(hold.Sparse(double.NaN,t+4*hz,0,4*hz)));
            Expect(hold.Spotify(30,t,t)==30&&double.IsNaN(hold.Spotify(double.NaN,t+3*hz)));
            Expect(hold.Fortnite(60,t,t)==60);hold.Clear();
            Expect(double.IsNaN(hold.Fortnite(double.NaN,t,t)));
        }
    }
}
