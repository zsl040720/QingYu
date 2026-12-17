using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Linq;

namespace QingYu {
    sealed class Readings {
        public int schema,connection,limit,gear;
        public bool online,on,smart;
        public bool? light;
        public int? rpm,target,cpu,gpu;
        public string mode,supply,notice,result;
        public int[][] profiles,tunes;
        public Readings() {
            schema=connection=gear=0;limit=2700;on=online=smart=false; light=null;
            rpm=target=cpu=gpu=null;mode="monitor";supply=notice=result="";profiles=tunes=null;
        }
    }
    sealed class Devices {
        public bool keyboard,razer,receiver,mute;
        public int? battery,keyBattery,volume;
        public bool? charging,mouse;
        public string name="罗技鼠标";
    }
    sealed class Scene {
        public Readings v=new Readings();
        public Devices dev=new Devices();
        public int mask=15, page, tab, which, point=2, brightness=60, color, fixedRpm=2000;
        public int[] delta=new int[5];
        public bool day,chart;
        public string hot="",down="",toast="";
        public readonly Dictionary<string,RectangleF> hits=new Dictionary<string,RectangleF>();
        public const int Width=448,Mini=200;
        public int Height {get{return page==2?310:page==3?284:page==1?220:201;}}
        public string Hit(float x,float y) {
            foreach(var item in hits) if(item.Value.Contains(x,y))return item.Key;
            return "";
        }
        Graphics g;
        static Color C(int rgb){return Color.FromArgb(255,(rgb>>16)&255,(rgb>>8)&255,rgb&255);}
        Color bg {get{return C(day?0xFCFCFD:0x101214);}}
        Color fg {get{return C(day?0x1C2329:0xF5F7F8);}}
        Color muted {get{return C(day?0x56616A:0xA1AAB4);}}
        Color line {get{return C(day?0xE1E5E9:0x2D3137);}}
        Color plate {get{return C(day?0xEFF1F4:0x202328);}}
        Color mint {get{return C(day?0x00765E:0x62E1BE);}}
        Color sun {get{return C(day?0xB34C0E:0xFFB66B);}}
        static readonly int[] palette={0x65DEFF,0x5FF5B7,0xFFC268,0xFF7793,0xB097FF,0xFFFFFF};
        public static int Swatch(int index){return palette[index];}
        static GraphicsPath Rounded(float x,float y,float w,float h,float r) {
            var p=new GraphicsPath(); float d=Math.Min(Math.Min(w,h),2*r);
            p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
            p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);p.CloseFigure();
            return p;
        }
        void Box(Color c,float x,float y,float w,float h,float r) {
            if(w<=0||h<=0)return;
            using(var path=Rounded(x,y,w,h,r)) using(var b=new SolidBrush(c))g.FillPath(b,path);
        }
        void Dot(Color c,float x,float y,float r){
            using(var b=new SolidBrush(c))g.FillEllipse(b,x-r,y-r,2*r,2*r);
        }
        void L(Color c,float width,params float[] coords) {
            PointF[] p=new PointF[coords.Length/2];
            for(int i=0;i<p.Length;i++)p[i]=new PointF(coords[i*2],coords[i*2+1]);
            using(var pen=new Pen(c,width){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})g.DrawLines(pen,p);
        }
        void T(string value,float x,float y,float size,Color col,bool bold=false,int align=0,float width=0) {
            if(String.IsNullOrEmpty(value))return;
            string face=value.Any(a=>a>255 && a!='—'&&a!='·')?"Microsoft YaHei UI":"Segoe UI";
            using(var f=new Font(face,size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var b=new SolidBrush(col))
            using(var fmt=new StringFormat(StringFormat.GenericTypographic){LineAlignment=StringAlignment.Center,
                  Alignment=(StringAlignment)align,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter}){
                if(width>0)g.DrawString(value,f,b,new RectangleF(x-width*align/2f,y-size,width,size*2),fmt);
                else g.DrawString(value,f,b,new PointF(x,y),fmt);
            }
        }
        static string N(int? val,string unit){return val.HasValue?val.Value.ToString()+unit:"—";}
        static int Bits(int n) {return Enumerable.Range(0,4).Count(i=>(n&(1<<i))!=0);}
        bool Zone(string id,float x,float y,float w,float h) {
            hits[id]=new RectangleF(x,y,w,h);return hot==id||down==id;
        }
        void Btn(string id,string label,float x,float y,float w,float h,bool selected=false) {
            bool over=Zone(id,x,y,w,h);
            Box(selected?mint:over?line:plate,x,y,w,h,9);
            if(down==id)Box(Color.FromArgb(32,fg),x,y,w,h,9);
            T(label,x+w/2,y+h/2,13,selected?bg:fg,selected,1);
        }
        public string Mode {get{return !v.online?"未连接":!v.on?"已关机":v.mode=="power"?"自动性能":v.mode=="quiet"?"自动静音":
            v.mode=="manual"?"手动 "+v.gear+" 档":v.mode=="fixed"?"定速":"仅监看";}}
        // 四张小图分别按设备结构绘制，可跟随缩放，避免拿相近型号的照片代替。
        void DeviceArt(int i,float cx,float cy,float scale) {
            var saved=g.Save();g.TranslateTransform(cx,cy);g.ScaleTransform(scale,scale);
            Color shell=C(0x515863),edge=C(0x2B3039),hi=C(0xCBD2DB),ink=C(0x13171C),accent=C(0x67E5C3);
            Box(Color.FromArgb(day?24:60,Color.Black),-26,17,52,6,3);
            if(i==0) {
                g.RotateTransform(13);
                Box(edge,-16,-24,32,49,15);
                using(var p=Rounded(-15,-25,30,48,15))
                using(var b=new LinearGradientBrush(new Point(-13,-3),new Point(16,3),Color.White,hi))g.FillPath(b,p);
                L(C(0x8E98A3),1,-14,-5,-5,-3,5,-3,14,-5);
                L(shell,1,0,-24,0,-15);Box(ink,-2.5f,-19,5,13,2.5f);Box(shell,-1.5f,-18,3,9,1.5f);
                L(C(0x909BA6),1.5f,-3,6,-4,9,-2,12,2,12,4,9,1,9);
            }else if(i==1) {
                Box(edge,-35,-13,70,31,5);Box(ink,-35,-16,70,31,5);
                for(int y=0;y<5;y++)for(int a=0;a<12;a++) {
                    if(y==4&&a>=4&&a<=7)continue;
                    Box(y==0&&a==0?accent:y==0||a==11||a==0?shell:hi,-32+a*5.4f,-13+5.5f*y,y==4&&a==3?26:4.25f,4.25f,1);
                }
                Dot(accent,29,11,1.5f);
            }else if(i==2) {
                using(var p=new Pen(edge,6)){g.DrawArc(p,-20,-22,40,43,157,226);}
                using(var p=new Pen(C(0x777F89),2)){g.DrawArc(p,-22,-24,44,45,176,192);}
                for(int j=-1;j<=1;j+=2){
                    Box(ink,j*19-7,-2,14,23,6);Box(shell,j*21-4,-1,8,20,4);
                    L(C(0x88E590),1.7f,j*24,4,j*24,12);
                }
                L(shell,2,-23,12,-24,20,-13,24);Box(hi,-14,22,9,4,2);
            }else {
                Box(ink,-31,-16,62,38,8);Box(shell,-31,-19,62,38,8);Box(edge,-29,-17,58,34,7);
                for(int j=0;j<7;j++)for(int side=-1;side<=1;side+=2)
                    L(C(0x5F6A78),1.3f,side*18,j*3-9,side*25,j*3-9);
                Dot(ink,0,0,16);Dot(accent,0,0,14);Dot(ink,0,0,12.5f);
                var before=g.Save();
                for(int j=0;j<10;j++){g.RotateTransform(36);L(C(0x7BA9AA),1.7f,3,1,7,1,10,4);}
                g.Restore(before);Dot(shell,0,0,4);Dot(hi,0,0,2);Box(accent,-4,18,8,1.5f,1);
            }
            g.Restore(saved);
        }
        void Wind(float x,float y,Color colour) {
            L(colour,2,x,y-4,x+11,y-4,x+13,y-6,x+13,y-8,x+11,y-9,x+9,y-8);
            L(colour,2,x+3,y,x+17,y,x+19,y-2,x+19,y-4);
            L(colour,2,x,y+4,x+11,y+4,x+13,y+6,x+12,y+8,x+9,y+8);
        }
        void Head(string name,bool back,string action) {
            if(back) {
                if(Zone("back",12,8,36,34))Box(line,12,8,36,34,10);
                L(fg,2,33,19,27,25,33,31);
            } else Wind(21,25,mint);
            T(name,back?54:51,25,16,fg,true);
            if(action!=null){
                if(Zone(action,390,7,44,36))Box(line,390,7,44,36,12);
                for(int i=0;i<2;i++){
                    float y=21+8*i;
                    L(fg,1.6f,403,y,421,y);
                    Dot(fg,408+i*8,y,3.2f);Dot(bg,408+i*8,y,1.5f);
                }
            }
            if(page==0){
                if(Zone("fold",390,7,44,36))Box(line,390,7,44,36,12);
                L(muted,1.8f,406,19,418,31);L(muted,1.8f,418,19,406,31);
            }else{
                if(Zone("fold",186,0,76,16))Box(line,198,3,52,6,3);
                Box(Color.FromArgb(100,muted),205,6,38,3,2);
            }
        }
        string Name(int i) {return i==0?String.IsNullOrWhiteSpace(dev.name)?"罗技鼠标":dev.name:
            i==1?"VK87":i==2?"雷蛇耳机":"BS2 Pro";}
        string Detail(int i) {
            if(i==0) return dev.battery!=null?N(dev.battery,"%")+(dev.charging==true?" · 充电":""):
                dev.mouse==true?"已连接":dev.receiver?"接收器已接入":"未连接";
            if(i==1) return dev.keyBattery!=null?N(dev.keyBattery,"%"):dev.keyboard?"接收器已接入":"未连接";
            if(i==2) return dev.mute?"已静音":dev.volume!=null?"音量 "+N(dev.volume,"%"):dev.razer?"声卡已接入":"未连接";
            return v.online&&v.on?N(v.rpm," 转"):Mode;
        }
        void Home() {
            Head("我的设备",false,null);
            if(Zone("settings",307,8,78,34))Box(line,307,8,78,34,10);
            T("管理设备",346,25,12.5f,muted,false,1);
            L(line,1,388,18,388,32);
            int count=Bits(mask);float step=416f/count, x=16;
            for(int i=0;i<4;i++) {
                if((mask&(1<<i))==0)continue;
                var id="device"+i;
                bool hover=Zone(id,x,50,step,110);
                if(hover)Box(down==id?line:plate,x+2,49,step-4,109,15);
                float mid=x+step/2;
                DeviceArt(i,mid,83-(hover?2:0),1);
                T(Name(i),mid,123,13,fg,true,1,step-6);
                T(Detail(i),mid,143,11.5f,i==3&&v.online||i==0&&dev.battery!=null?mint:muted,false,1,step-5);
                x+=step;
            }
            L(line,1,21,164,427,164);
            T("轻屿",23,182,12,muted);
            T("CPU  "+N(v.cpu,"°")+"       GPU  "+N(v.gpu,"°"),425,182,12,muted,false,2);
        }
        void Quick() {
            Head("BS2 Pro",false,"main");
            T("主菜单",383,25,12,muted,false,2);
            hits["main"]=new RectangleF(325,6,111,38);
            bool power=v.mode=="power",quiet=v.mode=="quiet";
            var tone=power?sun:mint;
            T(N(v.rpm,""),22,77,40,fg,true);
            T("转/分",132,85,12,muted);
            if(chart && v.profiles!=null) {
                int k=power?1:0;
                for(int p=0;p<=1;p++) {
                    int t=p==1?k:1-k;
                    var chartPts=new List<float>();
                    for(int i=0;i<5;i++) {
                        chartPts.Add(228+48*i);
                        chartPts.Add(99-40f*(v.profiles[t][i]+v.tunes[t][i]-1300)/(v.limit-1300));
                    }
                    L(p==1?tone:line,2,chartPts.ToArray());
                }
                T("CPU "+N(v.cpu,"°")+"    GPU "+N(v.gpu,"°"),420,111,12,muted,false,2);
            } else {
                int lit=v.limit==0?0:(int)Math.Round(28.0*v.rpm.GetValueOrDefault()/v.limit);
                for(int i=0;i<28;i++) {
                    int h=6+i/3;
                    Box(i<lit?tone:line,23+i*5.2f,114-h,3,h,1.5f);
                }
                for(int i=0;i<2;i++){
                    int x=277+i*101;
                    T(i==0?"CPU":"GPU",x,66,12,muted,true,1);
                    T(N(i==0?v.cpu:v.gpu,"°"),x,95,26,fg,true,1);
                }
                L(line,1,326,65,326,103);
            }
            for(int i=0;i<2;i++){
                bool a=i==0?quiet:power;
                int x=20+i*209; string key=i==0?"quiet":"power";
                bool active=v.online&&v.on&&(v.cpu!=null||v.gpu!=null);
                bool hover=active&&Zone(key,x,131,199,46);
                var hue=i==0?mint:sun;
                var ink=a?bg:active?fg:muted;
                Box(a?hue:hover?line:plate,x,131,199,46,14);
                if(down==key)Box(Color.FromArgb(30,fg),x,131,199,46,14);
                if(i==0){
                    Dot(ink,x+55,154,8); Dot(a?hue:hover?line:plate,x+59,150,7);
                } else {
                    L(ink,1.9f,x+58,145,x+48,155,x+55,155,x+52,163,x+62,152,x+56,152,x+58,145);
                }
                T(i==0?"自动静音":"自动性能",x+111,154,15,ink,true,1);
            }
            string hint=!v.online?"等待 BS2 Pro 连接":!v.on?"请先打开散热器":
              !v.cpu.HasValue&&!v.gpu.HasValue?"等待温度读数":v.mode=="monitor"?
              (v.smart?"当前仅监看，切换前请先退出飞智空间站":"选择模式后开始自动控温"):
              Mode+"   ·   目标 "+N(v.target," 转/分");
            T(Message(hint),224,197,12.5f,muted,false,1,408);
        }
        string Message(string hint){return toast!=""?toast:!String.IsNullOrEmpty(v.notice)?v.notice:hint;}
        void Settings() {
            Head("管理设备",true,null);
            for(int i=0;i<4;i++){
                string key="show"+i;
                int y=65+i*35;
                bool selected=(mask&(1<<i))!=0;
                if(Zone(key,18,y-16,412,32))Box(plate,18,y-16,412,32,8);
                T(Name(i),29,y,14,fg,true);T(Detail(i),367,y,12,muted,false,2);
                Box(selected?mint:line,380,y-9,36,19,10);
                Dot(selected?bg:fg,selected?406:390,y+0.5f,7);
            }
            L(line,1,24,195,424,195);
            Btn("theme",day?"浅色外观":"深色外观",20,207,129,32);
            Btn("chart",chart?"曲线视图":"转速视图",159,207,129,32);
            Btn("center","岛移至顶部中央",298,207,130,32);
            T(toast!=""?toast:"拖动小岛可移动位置，右键小岛可收进托盘",224,261,12,muted,false,1);
        }
        void DetailPage() {
            int i=page-4;
            Head(Name(i),true,null);
            DeviceArt(i,95,111,1.75f);
            T(Detail(i),194,88,23,fg,true);
            string sub=i==0?"罗技 LIGHTSPEED  ·  2.4 GHz":i==1?"VK87  ·  2.4 GHz":"Razer USB Sound Card";
            T(sub,195,123,13,muted);
            string note=i==0?dev.charging==true?"正在充电":dev.battery.HasValue?"当前电量":"暂无电量读数":
                i==1?"接收器未提供可用的键盘电量":"显示播放音量，不代表耳机电量";
            T(note,195,150,12,muted);
        }
        void Fine() {
            Head("BS2 Pro",true,null);
            T(Mode+"   ·   "+N(v.rpm," 转/分"),423,25,13,mint,true,2);
            for(int i=0;i<3;i++)Btn("tab"+i,new[]{"温控曲线","手动调速","灯光"}[i],20+i*138,53,132,32,tab==i);
            if(!v.online||v.profiles==null||!v.on) {
                T(v.online?"请打开散热器":"等待 BS2 Pro 连接",224,173,18,fg,true,1);
                T("检查供电和 Windows 蓝牙配对",224,206,13,muted,false,1);
                return;
            }
            string hint="当前供电上限 "+v.limit+" 转/分";
            if(tab==0) {
                Btn("edit0","静音",21,101,78,31,which==0);
                Btn("edit1","性能",21,139,78,31,which==1);
                Btn("reset","原厂曲线",21,177,78,31);
                var p=new List<float>();
                for(int i=0;i<5;i++){
                    float x=147+i*64;
                    float y=163-47f*(v.profiles[which][i]+delta[i]-1300)/(v.limit-1300);
                    p.Add(x);p.Add(y);
                    L(line,1,x,116,x,170);
                }
                L(mint,2.5f,p.ToArray());
                for(int i=0;i<5;i++){
                    float x=p[2*i],y=p[2*i+1];
                    var key="point"+i;
                    bool hover=Zone(key,x-30,91,60,119);
                    Dot(mint,x,y,point==i||hover?6:4);
                    Dot(bg,x,y,2);
                    T((v.profiles[which][i]+delta[i]).ToString(),x,y-14,12,fg,true,1);
                    if(i==point||hover)Box(plate,x-23,178,46,28,8);
                    T(new[]{"40°","55°","70°","80°","90°"}[i],x,192,13,point==i?mint:muted,true,1);
                }
                Adjust((v.profiles[which][point]+delta[point])+" 转","启动并应用","tune");
                hint="选择温度点后调整转速，每次 50 转";
            }else if(tab==1) {
                for(int i=1;i<=4;i++)Btn("gear"+i,i+" 档",20+(i-1)*104,105,96,41,v.mode=="manual"&&v.gear==i);
                Btn("release","停止软件调速，交还设备控制",20,162,408,39);
                Adjust(fixedRpm+" 转","使用固定转速","fixed");
            }else{
                for(int i=0;i<6;i++){
                    int x=54+68*i;
                    if(Zone("color"+i,x-24,96,48,52)||i==color){Dot(i==color?fg:muted,x,122,i==color?19:18);Dot(bg,x,122,17);}
                    Dot(line,x,122,15);Dot(C(palette[i]),x,122,14);
                }
                Btn("on","打开灯光",20,164,198,37,v.light==true);
                Btn("off","关闭灯光",229,164,199,37,v.light==false);
                Adjust("亮度 "+brightness+"%","应用纯色","color");
                hint="选颜色并调整亮度，点击应用后生效";
            }
            T(Message(hint),224,286,12,muted,false,1,403);
        }
        void Adjust(string value,string title,string cmd) {
            Btn("minus","−",20,222,44,40); Btn("plus","＋",178,222,44,40);
            T(value,121,242,14,fg,true,1);
            Btn(cmd,title,236,222,192,40,true);
        }
        public Bitmap Render(float scale,float progress) {
            hits.Clear();
            bool quick=page==1;
            float f=quick?Math.Max(0,Math.Min(1,progress)):1;
            float w=Mini+(Width-Mini)*f,h=36+(Height-36)*f;
            var b=new Bitmap((int)Math.Ceiling((w+12)*scale),(int)Math.Ceiling((h+12)*scale),PixelFormat.Format32bppPArgb);
            using(g=Graphics.FromImage(b)) {
                g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(scale,scale);g.TranslateTransform(6,6);
                float r=18+8*f;
                for(int j=5;j>=1;j--)Box(Color.FromArgb(7+j,Color.Black),-j*.75f,-j*.45f,w+1.5f*j,h+1.45f*j,r+j);
                Box(bg,0,0,w,h,r);
                using(var clip=Rounded(0,0,w,h,r))g.SetClip(clip);
                var state=g.Save();
                if(f<0.34f) {
                    g.TranslateTransform((w-Mini)/2,(h-36)/2);
                    Wind(14,18,v.mode=="power"?sun:mint);
                    T(v.online?N(v.rpm,""):"轻屿",43,18,15,fg,true);
                    T(v.online?"转/分":"设备",86,18,10.5f,muted);
                    L(line,1,123,11,123,25);
                    T("CPU "+N(v.cpu,"°"),159,18,12,fg,true,1);
                }else {
                    if(quick&&f<1) {
                        float factor=0.88f+0.12f*f;
                        g.TranslateTransform((w-Width*factor)/2,-8*(1-f));
                        g.ScaleTransform(factor,factor);
                    }
                    if(page==0)Home();else if(page==1)Quick();else if(page==2)Fine();
                    else if(page==3)Settings();else DetailPage();
                }
                g.Restore(state);
                if(f>0 && f<1){
                    float fade=f<0.34f?f/0.34f:(1-f)/0.66f;
                    using(var shade=new SolidBrush(Color.FromArgb((int)(240*fade*fade),bg)))
                        g.FillRectangle(shade,0,0,w,h);
                    hits.Clear();
                }
            }
            return b;
        }
    }
}
