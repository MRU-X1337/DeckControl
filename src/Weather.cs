using System;
using System.Collections.Generic;
using System.Net;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeckControl {
    internal sealed class Day {
        public DateTime Date;
        public int Code, Min, Max;
    }
    internal sealed class Forecast {
        public DateTime When;
        public int Temperature, Code;
        public bool Light;
        public Day[] Days;
    }
    internal sealed class Weather {
        static string Url {get{return "https://api.open-meteo.com/v1/forecast?"+StoreProfile.WeatherLocation+"&current=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min,weather_code&timezone=auto&forecast_days=3&timeformat=unixtime";}}
        static readonly DateTime Epoch = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        public static DateTime Local(DateTime utc){return utc.ToLocalTime();}
        static bool ValidTemperature(double? n){return n>=-80 && n<=65;}
        static int Temperature(double n){return (int)Math.Floor(n+.5);}
        public class Reading { public double? temperature_2m{get;set;} public int? weather_code{get;set;} public int? is_day{get;set;} public long time{get;set;} }
        public class Daily { public long?[] time{get;set;} public int?[] weather_code{get;set;} public double?[] temperature_2m_max{get;set;} public double?[] temperature_2m_min{get;set;} }
        public class Response {public Reading current{get;set;} public Daily daily{get;set;} }
        internal static Forecast Parse(string json,DateTime now){
            var response=new JavaScriptSerializer().Deserialize<Response>(json);
            if(response==null||response.current==null)throw new InvalidDataException();
            var c=response.current;var d=response.daily;
            var at=Epoch.AddSeconds(c.time);
            if(!ValidTemperature(c.temperature_2m)||!c.weather_code.HasValue||c.weather_code<0||c.weather_code>99||
                (c.is_day!=0&&c.is_day!=1)||!Current(now,at))throw new InvalidDataException();
            var f=new Forecast{When=at, Code=c.weather_code.Value,Temperature=Temperature(c.temperature_2m.Value),Light=c.is_day==1};
            var days=new List<Day>();
            if(d!=null&&d.time!=null)for(int i=0;i<Math.Min(3,d.time.Length);i++){
                if(d.weather_code==null||d.temperature_2m_max==null||d.temperature_2m_min==null||
                    i>=d.weather_code.Length||i>=d.temperature_2m_max.Length||i>=d.temperature_2m_min.Length||
                    !d.time[i].HasValue||!d.weather_code[i].HasValue||d.weather_code[i]<0||d.weather_code[i]>99||
                    !ValidTemperature(d.temperature_2m_max[i])||!ValidTemperature(d.temperature_2m_min[i]))continue;
                DateTime date;
                try{date=Local(Epoch.AddSeconds(d.time[i].Value)).Date;}
                catch(ArgumentOutOfRangeException){continue;}
                days.Add(new Day{Date=date,Code=d.weather_code[i].Value,Max=Temperature(d.temperature_2m_max[i].Value),Min=Temperature(d.temperature_2m_min[i].Value)});
            }
            f.Days=days.ToArray();return f;
        }
        internal static bool Current(DateTime now,DateTime at){
            var age=now-at;
            return age>=TimeSpan.FromMinutes(-20)&&age<TimeSpan.FromHours(2);
        }
        Forecast cache; readonly object gate=new object(); bool busy;
        int retry=1; DateTime due=DateTime.MinValue;
        internal Forecast Read(DateTime now){
            if(!StoreProfile.Personal||!StoreProfile.User.WeatherEnabled)return null;
            lock(gate){
                if(!busy&&(now>=due||due>now.AddMinutes(16))){
                    busy=true;
                    ThreadPool.QueueUserWorkItem(_=>Fetch());
                }
                return cache!=null&&Current(now,cache.When)?cache:null;
            }
        }
        void Fetch(){
            Forecast result=null;
            try{
                var request=(HttpWebRequest)WebRequest.Create(Url);
                request.UserAgent="DeckControl/2.2"; request.Accept="application/json";request.AllowAutoRedirect=false;
                request.Timeout=9000;request.ReadWriteTimeout=9000;
                using(var response=request.GetResponse())
                using(var r=new StreamReader(response.GetResponseStream())){
                    char[] buf=new char[32768]; int n=r.ReadBlock(buf,0,buf.Length);
                    if(n<buf.Length)result=Parse(new string(buf,0,n),DateTime.UtcNow);
                }
            }catch(Exception){}
            lock(gate){
                if(result!=null){cache=result;retry=1;due=DateTime.UtcNow.AddMinutes(15);}
                else{due=DateTime.UtcNow.AddMinutes(retry);retry=Math.Min(retry*2,15);}
                busy=false;
            }
        }
    }
}
