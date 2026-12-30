using System;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeckControl {
    // Read only data already published by the local sensor application. No
    // service activation, ACPI substitutions or attempts to open a driver.
    internal sealed class TemperatureSet {
        const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        static readonly Regex DimmPath = new Regex(@"\A/memory/dimm/([0-9]{1,2})/temperature/([0-9]{1,2})\z",Options);
        static readonly Regex DimmLabel = new Regex(@"\A(?:DIMM\s*#?([0-9]{1,2})|(?:SPD[ -]?Hub |DIMM |DRAM |RAM )?Temp(?:\.|erature|eratur)?)\z", Options);
        static readonly Regex CpuPath = new Regex(@"\A/intelcpu/0/temperature/[0-9]{1,3}\z",Options);
        internal readonly int Owner;
        internal double Package=double.NaN, Total=double.NaN;
        double hottest=double.NaN;
        ulong modules;
        internal TemperatureSet(int owner){Owner=owner;}
        internal double Memory {get{return modules!=0&&(modules&(modules-1))!=0?hottest:double.NaN;}}
        internal bool HasData {get{return !double.IsNaN(Package)||!double.IsNaN(Memory);}}
        internal void Add(string id,string label,string type,double value){
            if(String.IsNullOrEmpty(id)||String.IsNullOrEmpty(label)||label.Length>96||id.Length>96)return;
            label=label.Trim();
            // The LibreHardwareMonitor Sensor class stores native temperatures
            // in degrees Celsius. Ignore display strings, limits and other units.
            if(type=="Load"&&id=="/intelcpu/0/load/0"&&label=="CPU Total"&&value>=0&&value<=100){
                Total=value;return;
            }
            if(type!="Temperature"||!(value>=1&&value<=135))return;
            if(CpuPath.IsMatch(id)&&(label=="CPU Package"||label=="CPU-Paket")){
                Package=value;return;
            }
            Match path=DimmPath.Match(id);
            if(!path.Success)return;
            Match name=DimmLabel.Match(label);
            if(!name.Success)return;
            int slot=int.Parse(path.Groups[1].Value,CultureInfo.InvariantCulture);
            int index=int.Parse(path.Groups[2].Value,CultureInfo.InvariantCulture);
            // New providers publish temperature/0. Older versions use the
            // physical slot number for the actual reading and 0 for resolution.
            if(slot>=64||(index!=0&&index!=slot))return;
            if(name.Groups[1].Success&&int.Parse(name.Groups[1].Value,CultureInfo.InvariantCulture)!=slot)return;
            modules |= 1UL<<slot;
            if(double.IsNaN(hottest)||value>hottest)hottest=value;
        }
        internal bool Moved(TemperatureSet previous){
            return previous!=null && previous.Owner==Owner && Owner>0 &&
                (Change(Total,previous.Total)||Change(Package,previous.Package)||Change(Memory,previous.Memory));
        }
        static bool Change(double a,double b){return !double.IsNaN(a)&&!double.IsNaN(b)&&a!=b;}
    }

    // One instance per visible sensor page. WMI lacks a sample timestamp, so a
    // second sample with a change is needed before we trust the publisher.
    internal sealed class NativeTemperatures : IDisposable {
        static int busy;
        static long absentUntil;
        readonly object gate=new object();
        TemperatureSet latest;
        long sampled=-1,movement=-1,due;
        volatile bool closed;
        internal void Supplement(long now,ref double cpu,ref double ram){
            if(closed)return;
            if(!double.IsNaN(cpu)&&!double.IsNaN(ram)){
                lock(gate){latest=null;movement=sampled=-1;}
                return;
            }
            lock(gate){
                if(closed)return;
                Fill(now,ref cpu,ref ram);
                if(now<due||Stopwatch.GetTimestamp()<Interlocked.Read(ref absentUntil))return;
                due=now+1000;
            }
            if(Interlocked.CompareExchange(ref busy,1,0)!=0)return;
            bool queued=false;
            try{queued=ThreadPool.QueueUserWorkItem(Read,now);}
            catch(Exception){}
            finally{if(!queued)Interlocked.Exchange(ref busy,0);}
        }
        internal void Publish(long began,TemperatureSet value){
            lock(gate){
                if(closed||began<sampled)return;
                if(value==null||!value.HasData||latest==null||value.Owner!=latest.Owner||began-sampled>3500)movement=-1;
                else if(value.Moved(latest))movement=began;
                latest=value;sampled=began;
            }
        }
        internal void Fill(long now,ref double cpu,ref double ram){
            if(closed||latest==null||movement<0||now<sampled||now-sampled>3500||now-movement>10000)return;
            if(double.IsNaN(cpu))cpu=latest.Package;
            if(double.IsNaN(ram))ram=latest.Memory;
        }
        public void Dispose(){
            closed=true;
            lock(gate){latest=null;movement=sampled=-1;}
        }
        void Read(object request){
            var timer=Stopwatch.StartNew();
            TemperatureSet result=null;
            try {
                if(closed)return;
                // Don't even connect to WMI unless the user already started the
                // exact producer in this session. Skip ambiguous instances.
                Process[] sources=Process.GetProcessesByName("LibreHardwareMonitor");
                try{
                    if(sources.Length==1&&!closed){
                        var producer=sources[0];
                        using(var mine=Process.GetCurrentProcess()){
                            if(!producer.HasExited&&producer.SessionId==mine.SessionId){
                                var set=Receive(producer.Id);
                                if(!closed&&!producer.HasExited&&set.HasData&&timer.ElapsedMilliseconds<2500)result=set;
                            }
                        }
                    }
                }finally{foreach(var p in sources)p.Dispose();}
            }catch(Exception){}
            finally{
                if(!closed){
                    // Missing, disabled or slow publishers are not probed every second.
                    if(result==null)Interlocked.Exchange(ref absentUntil,Stopwatch.GetTimestamp()+60*Stopwatch.Frequency);
                    Publish((long)request,result);
                }
                Interlocked.Exchange(ref busy,0);
            }
        }
        TemperatureSet Receive(int owner){
            var value=new TemperatureSet(owner);
            var span=TimeSpan.FromMilliseconds(1200);
            var scope=new ManagementScope(@"\\.\root\LibreHardwareMonitor",new ConnectionOptions { Timeout=span, EnablePrivileges=false });
            var query=new ObjectQuery("SELECT Identifier, Name, SensorType, Value FROM Sensor WHERE "+
                "(SensorType='Temperature' AND (Identifier LIKE '/intelcpu/0/temperature/%' OR Identifier LIKE '/memory/dimm/%')) "+
                "OR (SensorType='Load' AND Identifier='/intelcpu/0/load/0')");
            var settings=new EnumerationOptions { ReturnImmediately=true, Rewindable=false, Timeout=span };
            int seen=0;
            if(closed)return value;
            using(var search=new ManagementObjectSearcher(scope,query,settings))
            using(var rows=search.Get()){
                foreach(ManagementObject row in rows)using(row){
                    if(closed||++seen>256)break;
                    object raw=row["Value"];
                    if(!(raw is float||raw is double))continue;
                    value.Add(row["Identifier"] as string,row["Name"] as string,row["SensorType"] as string,
                        Convert.ToDouble(raw,CultureInfo.InvariantCulture));
                }
            }
            return value;
        }
    }
}
