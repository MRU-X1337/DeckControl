using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace DeckControl {
    // Limit detection is intentionally narrow. Never search editable text, a
    // conversation, browser traffic, token stores or private CLI session files.
    internal static class WeeklyDisplay {
        const RegexOptions Opt=RegexOptions.CultureInvariant|RegexOptions.IgnoreCase;
        static readonly Regex Week=new Regex(@"\b(?:weekly|week|7[ -]days?|wöchentlich(?:e[snrm]?)?|woche|wochen(?:limit|kontingent|budget)|7[ -]tage)\b",Opt);
        static readonly Regex Other=new Regex(@"\b(?:daily|monthly|5\s*(?:h|hours?|std|stunden)|täglich|monatlich|(?<!7[ -])day)\b",Opt);
        static readonly Regex Left=new Regex(@"\b(?:available|remaining|left|verbleibend(?:e[snrm]?)?|übrig|verfügbar|frei|verbleiben)\b",Opt);
        static readonly Regex Used=new Regex(@"\b(?:used|consumed|genutzt|verbraucht|ausgeschöpft|verwendet)\b",Opt);
        static readonly Regex Percent=new Regex(@"(?<![\d.,+-])(\d{1,3}(?:[.,]\d{1,2})?)\s*%",Opt);
        internal static int? Parse(string label){
            if(String.IsNullOrWhiteSpace(label)||label.Length>180||!Week.IsMatch(label)||Other.IsMatch(label))return null;
            bool left=Left.IsMatch(label),used=Used.IsMatch(label);
            if(left==used)return null;
            var numbers=Percent.Matches(label);
            if(numbers.Count!=1)return null;
            double n;
            if(!double.TryParse(numbers[0].Groups[1].Value.Replace(',','.'),System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture,out n)||n>100)return null;
            return (int)Math.Round(left?n:100-n,MidpointRounding.AwayFromZero);
        }
        [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
        static bool Match(IntPtr h,string pkg){
            int pid;
            return h!=IntPtr.Zero&&h==GetForegroundWindow()&&GetWindowThreadProcessId(h,out pid)!=0&&pid>0&&
                !String.IsNullOrEmpty(pkg)&&String.Equals(AudioWindow.CodexPackage(AudioWindow.Exe(pid)),pkg,StringComparison.OrdinalIgnoreCase);
        }
        internal static int? Read(string pkg){
            if(!ConsoleSession.Local())return null;
            IntPtr h=GetForegroundWindow();
            if(!Match(h,pkg))return null;
            var root=AutomationElement.FromHandle(h);
            if(root==null)return null;
            // Accept explicitly labeled progress indicators or account menu items.
            // Filter in the provider before fetching a label. No clicks or menu changes.
            var target=new AndCondition(
                new PropertyCondition(AutomationElement.IsOffscreenProperty,false),
                new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ProgressBar),
                    new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.AutomationIdProperty,"weekly-rate-limit"),
                    new PropertyCondition(AutomationElement.AutomationIdProperty,"weekly-usage-limit")));
            var nodes=root.FindAll(TreeScope.Descendants,target);
            if(nodes.Count>64)return null;
            int? value=null;
            foreach(AutomationElement node in nodes){
                string title=node.Current.Name;
                if(String.IsNullOrEmpty(title)||title.Length>180||!Week.IsMatch(title))continue;
                int? next=Parse(title);
                if(!next.HasValue)next=Parse(title+" "+node.Current.HelpText);
                if(!next.HasValue)continue;
                if(value.HasValue&&next.Value!=value.Value)return null;
                value=next;
            }
            return Match(h,pkg)&&ConsoleSession.Local()?value:null;
        }
    }
}
