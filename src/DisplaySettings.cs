using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DeckControl {
    internal sealed class DisplayTiming {
        public uint SourceId {get;set;}
        public uint Width {get;set;}
        public uint Height {get;set;}
        public uint RateNumerator {get;set;}
        public uint RateDenominator {get;set;}
        public uint PixelClock {get;set;}
        public uint TotalWidth {get;set;}
        public uint TotalHeight {get;set;}

        // DISPLAYCONFIG_VIDEO_SIGNAL_INFO uses pairs of 32-bit quantities.
        internal ulong ActiveSize {get{return Width | ((ulong)Height << 32);}}
        internal ulong RasterSize {get{return TotalWidth | ((ulong)TotalHeight << 32);}}
        internal ulong VerticalRate {get{return RateNumerator | ((ulong)RateDenominator << 32);}}
        internal ulong HorizontalRate {get{return PixelClock | ((ulong)TotalWidth << 32);}}

        internal void Validate() {
            if(SourceId>63 || Width<320 || Width>16384 || Height<200 || Height>16384 ||
               TotalWidth<=Width || TotalWidth>32768 || TotalHeight<=Height || TotalHeight>32768 ||
               RateDenominator==0 || PixelClock==0)
                throw new InvalidDataException("Ungültiges Anzeigesignal.");
            double hz=(double)RateNumerator/RateDenominator;
            double actual=(double)PixelClock/TotalWidth/TotalHeight;
            if(hz<20 || hz>1000 || Math.Abs(actual-hz)>=0.05)
                throw new InvalidDataException("Pixeltakt und Bildfrequenz passen nicht zusammen.");
        }
    }

    internal sealed class DisplaySettings {
        // Slots are one-based. The final slot is the HDMI display. The order,
        // primary output, preferred paths and timings are all profile data.
        public uint[] Targets {get;set;}
        public string[] Models {get;set;}
        public string AlternativeTV {get;set;}
        public uint[] HdmiConnectors {get;set;}
        public int[] Order {get;set;}
        public int Primary {get;set;}
        public DisplayTiming[] Timings {get;set;}
        internal int HdmiSlot {get{return Targets.Length-1;}}
        internal bool HdmiLeft {get{return Order[0]==HdmiSlot;}}
        static bool Model(string value){
            return Regex.IsMatch(value??"", @"\A[A-Za-z0-9]{4,16}\z");
        }
        internal void Validate() {
            if(Targets==null || Targets.Length<3 || Targets.Length>5 ||
               Targets[0]!=0 || Targets.Distinct().Count()!=Targets.Length ||
               Targets.Contains(uint.MaxValue) || Models==null || Models.Length!=Targets.Length ||
               Models.Skip(1).Any(s=>!Model(s)) || !Model(AlternativeTV) ||
               HdmiConnectors==null || HdmiConnectors.Length==0 || HdmiConnectors.Length>16 ||
               HdmiConnectors.Any(n=>n>63) || HdmiConnectors.Distinct().Count()!=HdmiConnectors.Length)
                throw new InvalidDataException("Ungültige Bildschirmzuordnung.");
            if(Primary<1 || Primary>=HdmiSlot || Order==null || Order.Length!=HdmiSlot ||
               !Order.OrderBy(n=>n).SequenceEqual(Enumerable.Range(1,HdmiSlot)) ||
               (!HdmiLeft && Order[Order.Length-1]!=HdmiSlot))
                throw new InvalidDataException("Ungültige Bildschirmreihenfolge.");
            if(Timings==null || Timings.Length!=Targets.Length || Timings[0]!=null ||
               Timings.Skip(1).Any(t=>t==null) ||
               Timings.Skip(1).Select(t=>t.SourceId).Distinct().Count()!=HdmiSlot)
                throw new InvalidDataException("Unvollständige Anzeigeparameter.");
            foreach(var timing in Timings.Skip(1))timing.Validate();
        }
    }
}
