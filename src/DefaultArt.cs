using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace DeckControl {
    // All coordinates use a 144-unit grid shared with the frame painter.
    // The calling frame and application caches own the encoded images.
    internal static class DefaultArt {
        static readonly Color Ink=Color.FromArgb(20,27,38);
        static readonly Color Aqua=Color.FromArgb(104,232,218);
        static readonly Color Sky=Color.FromArgb(136,204,255);
        static readonly Color Gold=Color.FromArgb(255,199,107);
        static readonly Color Coral=Color.FromArgb(255,117,127);
        static readonly Color Violet=Color.FromArgb(208,177,255);

        internal static byte[] Png(string relative){
            // Treat the resource name purely as a drawing selector.
            string[] parts=(relative??"").Replace('\\','/').Split('/');
            if(parts.Length!=2||!parts[1].EndsWith(".png",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ungültige Grafikbezeichnung.");
            string name=parts[1].Substring(0,parts[1].Length-4);
            using(var bmp=new Bitmap(288,288,PixelFormat.Format32bppArgb))
            using(var bytes=new MemoryStream()){
                using(var g=Graphics.FromImage(bmp)){
                    g.ScaleTransform(2,2);
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    switch(parts[0]){
                        case "backgrounds": Meter(g,name);break;
                        case "keys": Key(g,name);break;
                        case "weather": Weather(g,name);break;
                        case "sensors": case "apps": case "dials": Badge(g,name);break;
                        default: throw new InvalidDataException("Unbekannte Grafikgruppe.");
                    }
                }
                bmp.Save(bytes,ImageFormat.Png);
                return bytes.ToArray();
            }
        }
        static Pen Stroke(Color c,float width){
            return new Pen(c,width){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        }
        static void Label(Graphics g,string text,int x,int y,int size,Color color){
            using(var font=new Font("Segoe UI",size,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(color))
            using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,
                    FormatFlags=StringFormatFlags.NoWrap})
                g.DrawString(text,font,brush,new PointF(x,y),format);
        }
        static void Dot(Graphics g,Color c,int x,int y,int radius){
            using(var brush=new SolidBrush(c))g.FillEllipse(brush,x-radius,y-radius,2*radius,2*radius);
        }
        static void Meter(Graphics g,string name){
            g.Clear(Ink);
            if(name=="fps"){
                // The live app icon occupies the left side of this header.
                Label(g,"FPS",93,21,26,Gold);
                using(var rule=Stroke(Color.FromArgb(61,74,95),3))g.DrawLine(rule,18,87,126,87);
                return;
            }
            Color accent=name=="cpu"?Sky:name=="gpu"?Aqua:Violet;
            Label(g,name.ToUpperInvariant(),72,18,26,accent);
            using(var rule=Stroke(accent,4)){
                g.DrawLine(rule,16,19,32,19);
                g.DrawLine(rule,112,19,128,19);
            }
            using(var rail=Stroke(Color.FromArgb(61,74,95),7))g.DrawLine(rail,19.5f,87.5f,124.5f,87.5f);
        }
        static void Speaker(Graphics g,Pen pen){
            g.DrawPolygon(pen,new[]{new Point(31,46),new Point(48,46),new Point(68,29),
                new Point(68,87),new Point(48,70),new Point(31,70)});
            g.DrawArc(pen,46,36,44,44,-45,90);
            g.DrawArc(pen,30,20,76,76,-47,94);
        }
        static void Display(Graphics g,Pen pen){
            g.DrawRectangle(pen,33,26,78,56);
            g.DrawLine(pen,72,83,72,95);
            g.DrawLine(pen,54,95,90,95);
        }
        static void Key(Graphics g,string resource){
            g.Clear(Ink);
            bool on=resource.EndsWith("-1",StringComparison.Ordinal);
            string key=on||resource.EndsWith("-0",StringComparison.Ordinal)
                ?resource.Substring(0,resource.Length-2):resource;
            bool teams=key.StartsWith("teams",StringComparison.Ordinal);
            bool share=key=="share"||key=="teamsshare";
            Color color=on?(share?Gold:Coral):(teams?Violet:Aqua);
            string title=null;
            using(var line=Stroke(color,7))
            using(var white=Stroke(Color.White,7)){
                switch(key){
                    case "mute": case "teamsmute":
                        g.DrawArc(line,58,18,28,28,180,180);
                        g.DrawLine(line,58,32,58,54);g.DrawLine(line,86,32,86,54);
                        g.DrawArc(line,58,40,28,28,0,180);
                        g.DrawArc(white,44,26,56,56,0,180);
                        g.DrawLine(white,72,83,72,95);g.DrawLine(white,58,95,86,95);
                        title=on?"Stumm":"Mikrofon";break;
                    case "share": case "teamsshare":
                        Display(g,line);
                        if(on)g.FillRectangle(Brushes.White,60,42,24,24);
                        else{
                            g.DrawLine(white,72,68,72,40);
                            g.DrawLines(white,new[]{new Point(58,54),new Point(72,40),new Point(86,54)});
                        }
                        title=on?"Beenden":"Teilen";break;
                    case "deafen":
                        Speaker(g,line);title=on?"Ton aus":"Ton an";break;
                    case "spotify":
                        g.FillPolygon(Brushes.White,new[]{new Point(42,24),new Point(88,56),new Point(42,88)});
                        g.DrawLine(line,100,26,100,86);break;
                    case "windowsapp":
                        Display(g,line);
                        g.DrawLine(white,58,67,86,40);g.DrawLine(white,67,40,86,40);
                        g.DrawLine(white,86,40,86,59);break;
                    case "onenote":
                        g.DrawRectangle(line,42,19,62,74);
                        for(int y=34;y<85;y+=21)g.DrawLine(white,34,y,49,y);
                        g.DrawLine(white,67,42,88,42);g.DrawLine(white,67,60,83,60);break;
                    case "web":
                        g.DrawEllipse(line,35,20,74,74);g.DrawEllipse(white,56,20,32,74);
                        g.DrawLine(line,35,57,109,57);title="Web";break;
                    case "camera":
                        g.DrawRectangle(line,31,34,82,56);g.DrawEllipse(white,56,46,32,32);
                        g.DrawLine(line,58,22,86,22);title="Kamera";break;
                    case "tv": case "monitor1": case "monitor2": case "monitor3":
                        Display(g,line);
                        Label(g,key=="tv"?"TV":key.Substring(7),72,52,32,Color.White);
                        title=key=="tv"?"Fernseher":"Monitor";break;
                    default: Label(g,"?",72,68,60,Aqua);return;
                }
                if(teams||key=="mute"||key=="deafen"||share)
                    Label(g,teams?"T":"D",17,18,21,teams?Violet:Sky);
                if(on&&!share){
                    using(var gap=Stroke(Ink,14))g.DrawLine(gap,39,23,105,89);
                    g.DrawLine(line,39,23,105,89);
                }
            }
            if(title!=null)Label(g,title,72,121,title.Length>8?22:25,Color.White);
        }
        static void Badge(Graphics g,string name){
            if(name.EndsWith("-dial",StringComparison.Ordinal))name=name.Substring(0,name.Length-5);
            if(name=="volume"||name=="winspeaker"||name=="windows"){
                g.TranslateTransform(-8,3);g.ScaleTransform(1.18f,1.18f);
                using(var line=Stroke(Aqua,9))Speaker(g,line);
                return;
            }
            Color color=Aqua;
            string letters;
            switch(name){
                case "chatlogo": case "teams": letters="T";color=Violet;break;
                case "discord": letters="D";color=Sky;break;
                case "spotify": letters="♫";break;
                case "outlook": letters="@";color=Sky;break;
                case "browser": letters="Web";color=Sky;break;
                case "chatgpt": letters="KI";break;
                case "gamepad": letters="FPS";color=Gold;break;
                default: letters=name.Length==0?"?":name.Substring(0,Math.Min(2,name.Length)).ToUpperInvariant();break;
            }
            Dot(g,color,72,72,65);
            Label(g,letters,72,68,letters.Length==1?86:letters.Length==2?67:52,Ink);
        }
        static void Weather(Graphics g,string name){
            string code=name.Split('-')[0];
            bool light=name.EndsWith("-day",StringComparison.Ordinal);
            if(code=="offline"){Label(g,"?",72,68,100,Sky);return;}
            if(code=="0"||code=="2"){
                int x=code=="0"?72:93,y=code=="0"?72:46;
                if(light){
                    Dot(g,Gold,x,y,27);
                    using(var rays=Stroke(Gold,9))for(int i=0;i<8;i++){
                        float a=(float)Math.Cos(i*Math.PI/4),b=(float)Math.Sin(i*Math.PI/4);
                        g.DrawLine(rays,x+38*a,y+38*b,x+45*a,y+45*b);
                    }
                }else{
                    using(var moon=Stroke(Sky,22))g.DrawArc(moon,x-30,y-30,60,60,15,240);
                }
                if(code=="0")return;
            }
            Color cloud=Color.FromArgb(224,236,255);
            Dot(g,cloud,37,71,23);Dot(g,cloud,68,57,32);Dot(g,cloud,103,67,27);
            using(var fill=new SolidBrush(cloud))g.FillRectangle(fill,37,61,66,33);
            using(var line=Stroke(Sky,9)){
                if(code=="45"){g.DrawLine(line,24,109,120,109);g.DrawLine(line,36,127,108,127);}
                if(code=="63")for(int x=44;x<=106;x+=31)g.DrawLine(line,x,108,x-11,127);
                if(code=="73")for(int x=39;x<=105;x+=33)Dot(g,Sky,x,118,9);
            }
            if(code=="95")using(var bolt=Stroke(Gold,12)){
                g.DrawLines(bolt,new[]{new Point(82,77),new Point(57,106),new Point(87,106),new Point(63,132)});
            }
        }
    }
}
