using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeckControl
{
// Check a visible weekly control. Only explicit opt-in permits the separate CLI.
// The mixer never waits on the server. No browser, account or credential files.
internal sealed class AudioWeek : IDisposable
{
    readonly object gate=new object();
    string package="";
    DateTime next=DateTime.MinValue;
    DateTime validUntil=DateTime.MinValue;
    int? remaining;
    bool failed;
    bool disposed;
    bool busy;
    int generation;
    Process current;

    static Dictionary<string,object> ObjectOf(Dictionary<string,object> record,string key) {
        object item;
        return record!=null && record.TryGetValue(key,out item) ? item as Dictionary<string,object>:null;
    }
    static bool Number(Dictionary<string,object> record,string key,out double n) {
        n=0;
        object item;
        if(record==null || !record.TryGetValue(key,out item) ||
           !(item is int || item is long || item is double || item is decimal || item is float))return false;
        n=Convert.ToDouble(item,CultureInfo.InvariantCulture);
        return !Double.IsNaN(n) && !Double.IsInfinity(n);
    }
    internal static int? Extract(Dictionary<string,object> data,DateTime now,out DateTime expires) {
        expires=DateTime.MaxValue;
        var bucket=ObjectOf(ObjectOf(data,"rateLimitsByLimitId"),"codex")??ObjectOf(data,"rateLimits");
        object id;
        if(bucket==null || (bucket.TryGetValue("limitId",out id) && id!=null && !object.Equals(id,"codex")))return null;
        foreach(string key in new string[] {"primary","secondary"}) {
            var window=ObjectOf(bucket,key);
            double minutes,used,reset;
            if(!Number(window,"windowDurationMins",out minutes) || minutes!=10080 ||
               !Number(window,"usedPercent",out used))continue;
            if(Number(window,"resetsAt",out reset)) {
                if(reset<0 || reset>253402300799d)return null;
                expires=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(reset);
                if(expires<=now)return null;
            }
            return (int)Math.Round(Math.Min(100.0,Math.Max(0.0,100.0-used)),MidpointRounding.AwayFromZero);
        }
        return null;
    }

    // Only the percentage and timestamps are retained. The app-server exits
    // between refreshes rather than sitting in memory during the whole session.
    internal string Label(string pkg) {
        if(String.IsNullOrEmpty(pkg))return null;
        lock(gate) {
            if(disposed)return null;
            DateTime now=DateTime.UtcNow;
            if(package!=pkg) {
                package=pkg;
                generation++;
                remaining=null;
                failed=false;
                next=DateTime.MinValue;
            }
            if(now>=validUntil)remaining=null;
            if(!busy && now>=next) {
                busy=true;
                int token=generation;
                ThreadPool.QueueUserWorkItem(delegate { Fetch(pkg,token); });
            }
            return remaining.HasValue ? "Limit "+remaining.Value.ToString(CultureInfo.InvariantCulture)+"%":
                failed ? "Limit –" : "Limit …";
        }
    }

    internal void Refresh() { lock(gate)next=DateTime.MinValue; }

    internal void Idle() {
        lock(gate) {
            if(!HelperOptions.Allows(Helper.Codex)){remaining=null;failed=false;next=DateTime.MinValue;}
            if(!busy)return;
            generation++;
            if(current!=null) {
                try { current.StandardInput.Close(); } catch(Exception) {}
            }
        }
    }

    static Process Create(string pkg) {
        string basePath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps",pkg,"app");
        if(!String.Equals(AudioWindow.CodexPackage(Path.Combine(basePath,"Codex.exe")),pkg,
                         StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
        string dir=Path.Combine(basePath,"resources");
        var p=new Process();
        p.StartInfo=new ProcessStartInfo {
            FileName=Path.Combine(dir,"codex.exe"),Arguments="app-server --stdio",WorkingDirectory=dir,
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true
        };
        return p;
    }
    static Dictionary<string,object> WaitResult(Process p,JavaScriptSerializer json,int expected) {
        for(int i=0;i<64;i++) {
            string line=p.StandardOutput.ReadLine();
            if(line==null)return null;
            Dictionary<string,object> message;
            try { message=json.DeserializeObject(line) as Dictionary<string,object>; }
            catch(ArgumentException) {continue;}
            catch(InvalidOperationException) {continue;}
            double id;
            if(Number(message,"id",out id) && id==expected)return ObjectOf(message,"result");
        }
        return null;
    }

    static void StopChild(Process p) {
        if(p==null)return;
        try { if(!p.HasExited)p.Kill(); } catch(Exception) {}
    }
    void Fetch(string pkg,int token) {
        DateTime reset=DateTime.MaxValue;
        int? value=null;
        Process p=null;
        Timer guard=null;
        try {
            if(!HelperOptions.Allows(Helper.Codex)){
                lock(gate){if(disposed||token!=generation)return;}
                value=WeeklyDisplay.Read(pkg);
                return;
            }
            lock(gate) {
                if(disposed || token!=generation||!HelperOptions.Allows(Helper.Codex))return;
                current=p=Create(pkg);
                p.Start();
            }
            guard=new Timer(delegate {StopChild(p);},null,20000,Timeout.Infinite);
            p.BeginErrorReadLine(); // drain stderr without storing it
            var json=new JavaScriptSerializer {MaxJsonLength=262144};
            p.StandardInput.AutoFlush=true;
            p.StandardInput.WriteLine("{\"method\":\"initialize\",\"id\":1,\"params\":{\"clientInfo\":{\"name\":\"deckcontrol\",\"title\":\"DeckControl\",\"version\":\"1.0.0\"}}}");
            if(WaitResult(p,json,1)==null)return;
            p.StandardInput.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
            p.StandardInput.WriteLine("{\"method\":\"account/rateLimits/read\",\"id\":2}");
            value=Extract(WaitResult(p,json,2),DateTime.UtcNow,out reset);
        } catch(Exception) {
            value=null;
        } finally {
            if(guard!=null)guard.Dispose();
            if(p!=null) {
                try { p.StandardInput.Close(); if(!p.WaitForExit(1200))StopChild(p); }
                catch(Exception) { StopChild(p); }
                p.Dispose();
            }
            lock(gate) {
                current=null;
                busy=false;
                if(!disposed && token==generation) {
                    var now=DateTime.UtcNow;
                    failed=!value.HasValue;
                    if(!failed) {
                        remaining=value;
                        validUntil=now.AddMinutes(3);
                        if(reset<validUntil)validUntil=reset;
                    }
                    if(HelperOptions.Allows(Helper.Codex))next=now.AddSeconds(failed?45:60);
                    else{
                        if(failed)remaining=null;
                        validUntil=now.AddSeconds(35);
                        next=now.AddSeconds(failed?12:25);
                    }
                    if(reset>now && reset<next)next=reset;
                }
            }
        }
    }
    public void Dispose() {
        lock(gate) {
            disposed=true;
            generation++;
            StopChild(current);
            remaining=null;
        }
    }
}
}
