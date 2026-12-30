using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Drawing;
using System.Drawing.Text;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Text;

namespace DeckControl {
    internal sealed class Art : IDisposable {
        internal static readonly Color Ink=Color.FromArgb(20,27,38);
        internal static readonly Color Ice=Color.FromArgb(117,224,255);
        static readonly Color Gray=Color.FromArgb(160,170,182),White=Color.White;
        internal static readonly CultureInfo German=CultureInfo.GetCultureInfo("de-DE");
        static readonly string[] Days={"So","Mo","Di","Mi","Do","Fr","Sa"};
        static readonly ImageCodecInfo Jpeg=ImageCodecInfo.GetImageEncoders().First(i=>i.FormatID==ImageFormat.Jpeg.Guid);
        readonly Color background;
        readonly Dictionary<string,Bitmap> images=new Dictionary<string,Bitmap>();
        readonly Dictionary<int,Font> fonts=new Dictionary<int,Font>();
        readonly Dictionary<Font,float> ascents=new Dictionary<Font,float>();
        // One controller thread owns the two work surfaces and the encoder buffer.
        readonly Bitmap keyCanvas=new Bitmap(120,120,PixelFormat.Format24bppRgb);
        readonly Bitmap stripCanvas=new Bitmap(200,100,PixelFormat.Format24bppRgb);
        readonly MemoryStream encoded=new MemoryStream(16384);
        Bitmap fpsLayer,musicLayer,focusLayer;
        string focusLabel,focusStatus,focusQuota;
        byte[] focusArt;
        string fpsTitle,songTitle,songArtist;
        byte[] fpsArt,songCover;
        static readonly Color Caption=Color.FromArgb(244,247,255);
        internal void Trim(){
            if(fpsLayer!=null){fpsLayer.Dispose();fpsLayer=null;}
            if(musicLayer!=null){musicLayer.Dispose();musicLayer=null;}
            if(focusLayer!=null){focusLayer.Dispose();focusLayer=null;}
            focusLabel=focusStatus=focusQuota=null;focusArt=null;
            fpsTitle=songTitle=songArtist=null;
            fpsArt=songCover=null;
        }
        readonly Dictionary<string,byte[]> cache=new Dictionary<string,byte[]>();
        readonly StringFormat format;
        readonly EncoderParameters jpegParams=new EncoderParameters(1);
        public Art(Color bg){
            background=bg;
            format=(StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags|=StringFormatFlags.NoWrap;
            jpegParams.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,95L);
        }
        public void Dispose(){
            foreach(var img in images.Values)img.Dispose();
            foreach(var f in fonts.Values){var family=f.FontFamily;f.Dispose();family.Dispose();}
            Trim();keyCanvas.Dispose();stripCanvas.Dispose();encoded.Dispose();
            format.Dispose();jpegParams.Dispose();
        }
        public Bitmap ImageFile(string key){
            Bitmap b;
            if(!images.TryGetValue(key,out b)){
                using(var stream=new MemoryStream(StoreProfile.Graphic(key+".png")))
                using(var src=Image.FromStream(stream))b=new Bitmap(src);
                images.Add(key,b);
            }
            return b;
        }
        static void Setup(Graphics g){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint=TextRenderingHint.AntiAlias;
        }
        internal static void Icon(Graphics g,byte[] data,int x,int y,int size){
            if(data==null||data.Length<16)return;
            try{using(var input=new MemoryStream(data))
            using(var image=Image.FromStream(input,false,false)){
                g.DrawImage(image,new Rectangle(x,y,size,size));
            }}catch(ArgumentException){}
        }
        internal Font Face(int size,bool bold=true,bool ui=false){
            int key=(size<<2)|(bold?1:0)|(ui?2:0);Font f;
            if(!fonts.TryGetValue(key,out f)){
                f=ui?new Font(bold?"Segoe UI Semibold":"Segoe UI",size,FontStyle.Regular,GraphicsUnit.Pixel):
                  new Font("Arial",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
                fonts.Add(key,f);
                // .NET Framework reuses this FontFamily when drawing outlined labels.
                var family=f.FontFamily;
                ascents.Add(f,f.Size*family.GetCellAscent(f.Style)/family.GetEmHeight(f.Style));
            }
            return f;
        }
        public void Text(Graphics g,string value,int x,int baseline,int size,Color c,int max=0,int align=0,bool ui=false,bool bold=true,int min=12){
            if(String.IsNullOrEmpty(value))return;
            if(max>0&&value.Length>96)value=value.Substring(0,Char.IsHighSurrogate(value[95])?95:96)+"…";
            Font f=Face(size,bold,ui);
            float len=g.MeasureString(value,f,10000,format).Width;
            if(max>0&&len>max){
                size=Math.Max(min,(int)(size*max/len)); f=Face(size,bold,ui);
                len=g.MeasureString(value,f,10000,format).Width;
                if(len>max){
                    while(value.Length>1&&g.MeasureString(value+"…",f,10000,format).Width>max){
                        int end=value.Length-1;
                        if(end>0&&Char.IsLowSurrogate(value[end]))end--;
                        value=value.Substring(0,end);
                    }
                    value+="…";len=g.MeasureString(value,f,10000,format).Width;
                }
            }
            float ascent=ascents[f];
            using(var b=new SolidBrush(c))g.DrawString(value,f,b,new PointF((float)Math.Round(x-(align<0?0:align>0?len:len/2)),(float)Math.Round(baseline-ascent)),format);
        }
        static void Bar(Graphics g,int x,int y,int width,int height,double amount,Color fill,Color rail){
            Pill(g,x,y,width,height,rail);
            if(amount>0)Pill(g,x,y,Math.Max(height,(int)Math.Round(width*Math.Min(1,amount))),height,fill);
        }
        static void Pill(Graphics g,int x,int y,int w,int h,Color c){
            using(var b=new SolidBrush(c)){
                g.FillRectangle(b,x+h/2f,y,w-h,h);g.FillEllipse(b,x,y,h,h);g.FillEllipse(b,x+w-h,y,h,h);
            }
        }
        internal byte[] Pack(Bitmap bmp){
            encoded.SetLength(0);
            bmp.Save(encoded,Jpeg,jpegParams);
            return encoded.ToArray(); // Ownership of each JPEG passes to the async USB queue.
        }
        public byte[] KeyFrame(Action<Graphics> body){
            using(var g=Graphics.FromImage(keyCanvas)){Setup(g);g.Clear(Color.Black);g.ScaleTransform(120f/144,120f/144);body(g);}
            return Pack(keyCanvas);
        }
        public byte[] StripFrame(Action<Graphics> body){
            using(var g=Graphics.FromImage(stripCanvas)){Setup(g);g.Clear(background);body(g);}
            return Pack(stripCanvas);
        }
        void Label(Graphics g,string value,int size,int limit){
            // Preserve the original Stream Deck one-pixel black title outline.
            Font f=Face(size);
            float len=g.MeasureString(value,f,10000,format).Width;
            if(len>limit){size=(int)(size*limit/len);f=Face(size);len=g.MeasureString(value,f,10000,format).Width;}
            using(var path=new GraphicsPath())
            using(var pen=new Pen(Color.Black,2){LineJoin=LineJoin.Round}){
                path.AddString(value,f.FontFamily,(int)f.Style,f.Size,new PointF((float)Math.Round(72-len/2),(float)Math.Round(136-ascents[f])),format);
                g.DrawPath(pen,path);g.FillPath(Brushes.White,path);
            }
        }
        public byte[] Fixed(string action,bool on,bool unknown=false){
            string key=action+"-"+(on?1:0);byte[] frame;
            string variant=unknown?action+"-unknown":key;
            if(cache.TryGetValue(variant,out frame))return frame;
            if(action=="strip-off")frame=StripFrame(g=>g.Clear(Color.Black));
            else frame=KeyFrame(g=>{
                if(action.Length==0)return;
                // The finished JPEG is cached. There is no need to retain another bitmap.
                using(var input=new MemoryStream(StoreProfile.Graphic("keys/"+key+".png")))
                using(var src=Image.FromStream(input))
                using(var img=new Bitmap(src))g.DrawImage(img,0,0,144,144);
                if(unknown){
                    using(var dot=new SolidBrush(Color.FromArgb(46,66,95)))g.FillEllipse(dot,105,6,33,33);
                    using(var rim=new Pen(Ice,2))g.DrawEllipse(rim,105,6,33,33);
                    Text(g,"?",122,32,25,White);
                }
                if(action=="spotify")Label(g,"Spotify",28,122);
                if(action=="windowsapp")Label(g,"Windows App",18,130);
                if(action=="onenote")Label(g,"OneNote",26,128);
            });
            return cache[variant]=frame;
        }
        internal byte[] Counter(string role,int count,string chatBadge=null){
            // Teams follows the taskbar: only positive counts get a badge.
            bool chat=role=="teams";
            return KeyFrame(g=>{
                g.Clear(background);
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.DrawImage(ImageFile(chat?"apps/chatlogo":"apps/outlook"),13,20,92,92);
                using(var sf=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap})
                using(var font=new Font("Segoe UI",25,FontStyle.Bold,GraphicsUnit.Pixel)){
                    g.DrawString(chat?"Teams":"Outlook",font,Brushes.White,new RectangleF(0,108,144,34),sf);
                    if(chat&&String.IsNullOrEmpty(chatBadge))return;
                    string number=chat?chatBadge:count>9999?"9999+":Digits(count);
                    int w=number.Length==1?48:52+(number.Length-1)*13;
                    int size=number.Length<=2?31:number.Length==3?28:25;
                    Color fill=count<0?Color.FromArgb(57,78,106):count==0?Color.FromArgb(26,94,152):Color.FromArgb(211,41,69);
                    using(var digit=new Font("Segoe UI",size,FontStyle.Bold,GraphicsUnit.Pixel))
                    using(var border=new Pen(background,5))
                    using(var bubble=new GraphicsPath())
                    using(var brush=new SolidBrush(fill)){
                        bubble.AddArc(138-w,6,46,46,90,180);
                        bubble.AddArc(92,6,46,46,270,180);
                        bubble.CloseFigure();
                        g.DrawPath(border,bubble);g.FillPath(brush,bubble);
                        g.DrawString(number,digit,Brushes.White,new RectangleF(138-w,4,w,47),sf);
                    }
                }
            });
        }
        internal static int Number(double v,int max){
            return double.IsNaN(v)||v<0||v>max ? -1 : (int)Math.Floor(v+.5);
        }
        internal static string Digits(int n){return n<0?"–":n.ToString(CultureInfo.InvariantCulture);}
        void Row(Graphics g,int v,int y,string unit,Color accent){
            string digits=Digits(v);
            int digitWidth=(int)Math.Round(46*.556*digits.Length);
            int unitWidth=unit=="%"?25:31;
            Text(g,digits,72-(unitWidth+4)/2,y,46,v<0?Gray:White);
            Text(g,unit,72+(digitWidth+4)/2,y-2,28,v<0?Gray:accent);
        }
        public byte[] Meter(string action,int v,int temp){
            return KeyFrame(g=>{
                g.DrawImage(ImageFile("backgrounds/"+action),0,0,144,144);
                Color hi=action=="cpu"?Color.FromArgb(100,228,255):action=="gpu"?Color.FromArgb(101,239,176):Color.FromArgb(211,177,255);
                Color lo=action=="cpu"?Color.FromArgb(16,140,209):action=="gpu"?Color.FromArgb(20,183,121):Color.FromArgb(153,96,249);
                Row(g,v,77,"%",hi);Row(g,temp,131,"°C",hi);
                if(v>0){
                    float w=Math.Max(3,112*v/100f);
                    using(var brush=new LinearGradientBrush(new RectangleF(16,84,w+1,7),lo,hi,0f))
                    using(var p=new Pen(brush,Math.Min(7,w))){
                        p.StartCap=LineCap.Round;p.EndCap=LineCap.Round;
                        if(w<8)g.FillEllipse(brush,16,84,w,7);else g.DrawLine(p,19.5f,87.5f,16+w-3.5f,87.5f);
                    }
                }
            });
        }
        // Same 1/1000-em advance table and break positions as the existing sensor display.
        static readonly int[] Widths={278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,
            556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,975,
            722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,667,778,722,667,
            611,722,667,944,667,667,611,333,278,333,584,556,333,556,611,556,611,556,333,
            611,611,278,278,556,278,889,611,611,611,611,389,556,333,611,556,778,556,556,500,389,280,389,584};
        static int Advance(string value){
            int w=0;
            foreach(char c in value)w+=c>=32&&c<=126?Widths[c-32]:1100;
            return w;
        }
        void CaptionLine(Graphics g,string value,int y,int size,int width){
            if(Advance(value)*size>width*1000){
                int len=value.Length;
                while(len>0&&(Advance(value.Substring(0,len))+1100)*size>width*1000)len--;
                value=value.Substring(0,len).TrimEnd()+"…";
            }
            Text(g,value,72,y,size,Caption);
        }
        void DrawCaption(Graphics g,string app){
            if(String.IsNullOrEmpty(app))return;
            if(app.Length>128)app=app.Substring(0,128);
            app=System.Text.RegularExpressions.Regex.Replace(app,@"[\p{Cc}\p{Cf}\p{Cs}\uFFFE\uFFFF\s]+"," ").Trim().Normalize();
            if(app.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))app=app.Substring(0,app.Length-4);
            if(app.Length==0)return;
            int size=Math.Min(31,120000/Math.Max(1,Advance(app)));
            if(size>=18){Text(g,app,72,113+(int)Math.Floor(.34*size+.5),size,Caption);return;}
            string left=null,right=null;
            int best=Int32.MaxValue;
            for(int i=0;i<app.Length-1;i++){
                if(app[i]!=' '&&app[i]!='-')continue;
                string a=app.Substring(0,i+1).TrimEnd(),b=app.Substring(i+1).TrimStart();
                int w=Math.Max(Advance(a),Advance(b));
                if(a.Length>0&&b.Length>0&&w<best){best=w;left=a;right=b;}
            }
            if(left==null){CaptionLine(g,app,119,18,118);return;}
            size=Math.Max(17,Math.Min(21,116000/best));
            CaptionLine(g,left,110,size,116);CaptionLine(g,right,132,size,116);
        }
        internal byte[] Fps(int n,string app,byte[] icon){
            // App changes invalidate the artwork. A new measurement only changes the number.
            if(fpsLayer==null||fpsTitle!=app||fpsArt!=icon){
                if(fpsLayer==null)fpsLayer=new Bitmap(120,120,PixelFormat.Format24bppRgb);
                using(var g=Graphics.FromImage(fpsLayer)){
                    Setup(g);g.Clear(Color.Black);g.ScaleTransform(120f/144,120f/144);
                    g.DrawImage(ImageFile("backgrounds/fps"),0,0,144,144);
                    Icon(g,icon??FrameMeter.Fallback,22,4,36);
                    DrawCaption(g,app);
                }
                fpsTitle=app;fpsArt=icon;
            }
            using(var g=Graphics.FromImage(keyCanvas)){
                g.DrawImageUnscaled(fpsLayer,0,0);
                Setup(g);g.ScaleTransform(120f/144,120f/144);
                Text(g,Digits(n),72,77,46,n<0?Gray:White,132);
            }
            return Pack(keyCanvas);
        }
        void WeatherIcon(Graphics g,int code,bool isDay,int x,int y,int size){
            var id=code<0?"offline":code==0?"0":code<=2?"2":code==45||code==48?"45":code>=95?"95":
                  (code>=71&&code<=77)||code==85||code==86?"73":code>=50?"63":"3";
            g.DrawImage(ImageFile("weather/"+id+(isDay?"-day":"-night")),x-size/2,y-size/2,size,size);
        }
        public byte[] Clock(DateTime now,Forecast data,bool forecast){
            return KeyFrame(g=>{
                g.Clear(background);var local=Weather.Local(now);
                if(forecast&&data!=null&&data.Days.Any(d=>d.Date>=local.Date)){
                    Text(g,local.ToString("dd.MM.yyyy"),72,24,21,Ice);
                    using(var p=new Pen(Color.FromArgb(44,73,101),2))g.DrawLine(p,13,32,131,32);
                    int y=55;
                    foreach(var d in data.Days.Where(d=>d.Date>=local.Date).Take(3)){
                        Text(g,Days[(int)d.Date.DayOfWeek],7,y+6,21,Color.FromArgb(202,234,255),32,-1);
                        WeatherIcon(g,d.Code,true,55,y-2,33);
                        Text(g,d.Max+"°",103,y+6,21,White,34,1);Text(g,d.Min+"°",140,y+6,19,Ice,34,1);
                        y+=34;
                    }
                }else{
                    Text(g,local.ToString("HH:mm"),72,43,45,White);
                    Text(g,Days[(int)local.DayOfWeek]+" "+local.ToString("dd.MM."),72,73,26,Ice);
                    using(var p=new Pen(Color.FromArgb(44,73,101),2))g.DrawLine(p,13,82,131,82);
                    string temp=data==null?"–°":data.Temperature+"°";
                    Text(g,temp,41,130,temp.Length>=4?32:temp.Length==3?40:46,White,72);
                    WeatherIcon(g,data==null?-1:data.Code,data!=null&&data.Light,108,113,58);
                }
                if(data!=null&&now-data.When>TimeSpan.FromMinutes(45))
                    using(var dot=new SolidBrush(Color.FromArgb(255,197,91)))g.FillEllipse(dot,128,8,8,8);
            });
        }
        internal byte[] Closed(string role){
            string key=role+"-closed";byte[] frame;
            if(cache.TryGetValue(key,out frame))return frame;
            string label=role=="teams"?"Teams":role=="discord"?"Discord":"Spotify";
            return cache[key]=StripFrame(g=>{
                g.DrawImage(ImageFile("apps/"+role),82,10,36,36);
                Text(g,label+" öffnen",100,64,16,White,182,0,true);
                Text(g,"Nicht gestartet",100,84,16,Color.FromArgb(182,185,191),182,0,true);
            });
        }
        void ChatIcon(Graphics g,string role,string status){
            if(String.IsNullOrEmpty(status)){g.DrawImage(ImageFile("apps/"+role),16,40,48,48);return;}
            var save=g.Save();
            try{
                // AppKlang paints the marker in the source logo's 192 x 192 grid.
                g.TranslateTransform(16,40);
                g.ScaleTransform(.25f,.25f);
                g.DrawImage(ImageFile("apps/"+role+"-dial"),0,0,192,192);
                Color color;
                switch(status){
                    case "online":color=Color.FromArgb(50,213,128);break;
                    case "away":color=Color.FromArgb(255,191,56);break;
                    case "stream":color=Color.FromArgb(178,111,255);break;
                    case "offline":color=Color.FromArgb(175,186,205);break;
                    case "busy":case "dnd":color=Color.FromArgb(255,70,88);break;
                    default:return;
                }
                using(var border=new SolidBrush(background))
                using(var dot=new SolidBrush(color))
                using(var pen=new Pen(background,8)){
                    pen.StartCap=pen.EndCap=LineCap.Round;pen.LineJoin=LineJoin.Round;
                    g.FillEllipse(border,107,105,84,84);
                    g.FillEllipse(dot,115,113,68,68);
                    if(status=="online")g.DrawLines(pen,new[]{new Point(132,148),new Point(144,160),new Point(167,135)});
                    else if(status=="away")g.DrawLines(pen,new[]{new Point(149,129),new Point(149,148),new Point(162,156)});
                    else if(status=="dnd")g.DrawLine(pen,132,147,166,147);
                    else if(status=="offline")g.FillEllipse(border,131,129,36,36);
                    else if(status=="stream")g.FillPolygon(border,new[]{new Point(141,130),new Point(141,164),new Point(166,147)});
                }
            }finally{g.Restore(save);}
        }
        void VolumeLabel(Graphics g,AudioInfo a,string role){
            if(role=="focus"&&!String.IsNullOrEmpty(a.Weekly)){
                string limit=a.Weekly.Replace(" frei","").Replace(" %","%");
                if(!limit.StartsWith("Limit ",StringComparison.Ordinal))limit="Limit "+limit;
                Text(g,"ChatGPT",66,29,15,White,65,1,true);
                Text(g,limit,70,30,24,White,128,-1,true);
                g.DrawImage(ImageFile("apps/chatgpt"),16,40,48,48);
            }else{
                string title=role=="teams"?"Teams":role=="discord"?"Discord":role=="spotify"?"Spotify":a.Name;
                Text(g,title,16,29,16,White,172,-1,true);
                if(role=="teams"||role=="discord")ChatIcon(g,role,a.Presence);
                else if(role=="focus"&&title=="Teams")ChatIcon(g,"teams",a.Presence);
                else if(role=="focus"&&title=="Discord")ChatIcon(g,"discord",a.Presence);
                else if(role=="spotify")g.DrawImage(ImageFile("apps/spotify"),16,40,48,48);
                else Icon(g,a.Icon,16,40,48);
            }
        }
        internal byte[] Volume(AudioInfo a,string role){
            if(role=="focus"&&(focusLayer==null||focusLabel!=a.Name||focusStatus!=a.Presence||focusQuota!=a.Weekly||focusArt!=a.Icon)){
                if(focusLayer==null)focusLayer=new Bitmap(200,100,PixelFormat.Format24bppRgb);
                using(var g=Graphics.FromImage(focusLayer)){
                    Setup(g);g.Clear(background);VolumeLabel(g,a,role);
                }
                focusLabel=a.Name;focusStatus=a.Presence;focusQuota=a.Weekly;focusArt=a.Icon;
            }
            return StripFrame(g=>{
                if(role=="focus")g.DrawImageUnscaled(focusLayer,0,0);
                else VolumeLabel(g,a,role);
                Text(g,!a.Available?"–":a.Muted?"Stumm":a.Volume+"%",184,65,24,White,108,1,true);
                Bar(g,76,74,108,12,!a.Available||a.Muted?0:a.Volume/100d,a.Volume>100?Color.Tomato:White,Color.FromArgb(103,108,115));
            });
        }
        // Match the word spacing, title cutoff and surrogate pairs in the installed player.
        static string TrackLabel(string value,int size){
            if(String.IsNullOrEmpty(value))return "";
            string clean=System.Text.RegularExpressions.Regex.Replace(value,@"[\u0000-\u001f\u007f-\u009f\ufffe\uffff\s]+"," ").Trim();
            double width=0;
            for(int i=0;i<clean.Length;i++){
                char c=clean[i];
                double units="iljI.,:'!| ".IndexOf(c)>=0?.33:"MW@%&".IndexOf(c)>=0?1:
                    ((c>='A'&&c<='Z')||"ÄÖÜ".IndexOf(c)>=0)?.77:c>0x2ff?1.12:c=='m'||c=='w'?.93:.62;
                width+=units*size;
                if(width>139-size)return clean.Substring(0,i)+"…";
                if(Char.IsSurrogatePair(clean,i))i++;
            }
            return clean;
        }
        public byte[] Music(Track t,AudioInfo volume,bool adjust){
            if(adjust)return Volume(volume,"spotify");
            if(!t.Running)return Closed("spotify");
            if(musicLayer==null||songTitle!=t.Title||songArtist!=t.Artist||songCover!=t.Cover){
                if(musicLayer==null)musicLayer=new Bitmap(200,100,PixelFormat.Format24bppRgb);
                using(var g=Graphics.FromImage(musicLayer)){
                    Setup(g);g.Clear(background);
                    if(t.Cover==null)g.DrawImage(ImageFile("apps/spotify"),6,8,42,42);
                    else Icon(g,t.Cover,7,9,40);
                    Text(g,TrackLabel(String.IsNullOrEmpty(t.Title)?"Spotify":t.Title,16),54,25,16,White,139,-1,true);
                    Text(g,TrackLabel(t.Artist,15),54,45,15,Color.FromArgb(186,190,196),139,-1,true,false);
                }
                songTitle=t.Title;songArtist=t.Artist;songCover=t.Cover;
            }
            return StripFrame(g=>{
                g.DrawImageUnscaled(musicLayer,0,0);
                Text(g,Track.Time(t.Position),7,72,14,White,49,-1,true,false);
                Text(g,Track.Time(t.Duration),193,72,14,White,49,1,true,false);
                Color enabled=Color.FromArgb(30,215,96);
                using(var p=new Pen(t.Shuffle?enabled:White,2)){
                    p.StartCap=p.EndCap=LineCap.Round;p.LineJoin=LineJoin.Round;
                    using(var path=new GraphicsPath()){
                        path.AddLine(62,60,64,60);
                        path.AddBezier(64,60,66,60,67.67f,61.33f,69,64);
                        path.AddLine(69,64,72,69);
                        path.AddBezier(72,69,73.33f,71,75,72,77,72);
                        path.AddLine(77,72,79,72);
                        path.StartFigure();path.AddLines(new[]{new Point(76,69),new Point(79,72),new Point(76,75)});
                        path.StartFigure();path.AddLine(62,72,64,72);
                        path.AddBezier(64,72,65.33f,72,66.67f,71,68,69);
                        path.StartFigure();path.AddBezier(72,63,73.33f,61,75,60,77,60);path.AddLine(77,60,79,60);
                        path.StartFigure();path.AddLines(new[]{new Point(76,57),new Point(79,60),new Point(76,63)});
                        g.DrawPath(p,path);
                    }
                }
                if(t.Playing){g.FillRectangle(Brushes.White,94,58,4,16);g.FillRectangle(Brushes.White,102,58,4,16);}
                else g.FillPolygon(Brushes.White,new[]{new Point(95,57),new Point(109,66),new Point(95,75)});
                using(var p=new Pen(t.Repeat>0?enabled:White,2)){
                    p.StartCap=p.EndCap=LineCap.Round;p.LineJoin=LineJoin.Round;
                    g.DrawLines(p,new[]{new Point(121,67),new Point(121,63),new Point(122,60),new Point(125,59),new Point(135,59)});
                    g.DrawLines(p,new[]{new Point(132,56),new Point(135,59),new Point(132,62)});
                    g.DrawLines(p,new[]{new Point(137,65),new Point(137,69),new Point(136,72),new Point(133,73),new Point(123,73)});
                    g.DrawLines(p,new[]{new Point(126,70),new Point(123,73),new Point(126,76)});
                }
                if(t.Repeat==2)Text(g,"1",129,70,10,enabled);
                Pill(g,8,85,184,5,Color.FromArgb(103,111,124));
                int width=t.Duration>0?(int)Math.Floor(184.0*Math.Min(t.Position,t.Duration)/t.Duration+.5):0;
                if(width>=5)Pill(g,8,85,width,5,White);
                else if(width>0)g.FillEllipse(Brushes.White,8,85,width,5);
            });
        }
    }
}
