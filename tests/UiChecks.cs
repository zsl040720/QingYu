using System;
using System.Drawing;
using System.Drawing.Text;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Collections.Generic;
using System.IO;

namespace QingYu
{
    // 独立的离屏检查程序。仅使用 Scene 的绘制与命中检测，不启动窗口和设备控制器。
    internal static class UiChecks
    {
        private const string Output = "check-ui";
        private static int frames, probes, checkedStates;
        private sealed class Sample
        {
            public readonly string Title;
            public readonly int Page;
            public readonly float Progress;
            public readonly Action<Scene> Prepare;
            public Sample(string title, int page, Action<Scene> prepare=null, float progress=1)
            {
                Title=title; Page=page; Progress=progress; Prepare=prepare;
            }
            public Scene Make(bool day)
            {
                var s = new Scene {
                    day=day, page=Page, mask=15,
                    v=new Readings {
                        schema=1, online=true, on=true, smart=true, connection=1, limit=3300,
                        rpm=2160, target=2200, cpu=62, gpu=45, gear=2, light=true,
                        mode="quiet", supply="强劲供电",
                        profiles=new[]{new[]{1300,1900,2700,3000,3300},new[]{1700,2400,3300,3300,3300}},
                        tunes=new[]{new int[5],new int[5]}
                    },
                    dev=new Devices {
                        receiver=true, mouse=true, name="PRO X 2", battery=78, charging=false,
                        keyboard=true, keyBattery=null, razer=true, volume=64, mute=false
                    }
                };
                if (Prepare!=null) Prepare(s);
                return s;
            }
        }

        private static readonly Sample Folded = new Sample("收起",1,null,0);
        private static readonly Sample Quick = new Sample("自动静音",1);
        private static readonly Sample Home = new Sample("主菜单",0);
        private static readonly Sample[] Samples = {
            Folded, new Sample("展开中 · 50%",1,null,0.5f),
            new Sample("展开中 · 75%",1,null,0.75f), Quick,
            new Sample("悬停性能",1,s=>s.hot="power"),
            new Sample("按下性能",1,s=>s.down=s.hot="power"),
            new Sample("自动性能",1,s=>{s.v.mode="power";s.v.rpm=2790;s.v.target=2820;}),
            new Sample("曲线视图",1,s=>s.chart=true),
            new Sample("单路温度",1,s=>s.v.gpu=null),
            new Sample("等待测温",1,s=>{s.v.cpu=s.v.gpu=null;s.v.mode="monitor";}),
            new Sample("仅监看",1,s=>s.v.mode="monitor"),
            new Sample("散热器关机",1,s=>{s.v.on=false;s.v.rpm=0;s.v.mode="monitor";}),
            new Sample("散热器离线",1,s=>s.v=new Readings()),
            Home, new Sample("悬停键盘",0,s=>s.hot="device1"),
            new Sample("按下耳机",0,s=>s.down=s.hot="device2"),
            new Sample("隐藏设备",0,s=>s.mask=9),
            new Sample("外设离线",0,s=>{s.dev=new Devices();s.v=new Readings();}),
            new Sample("曲线精调",2), new Sample("修改性能点",2,s=>{s.which=1;s.point=1;s.delta[1]=50;s.hot="point1";}),
            new Sample("档位与定速",2,s=>s.tab=1),
            new Sample("按下档位",2,s=>{s.tab=1;s.down=s.hot="gear3";s.v.mode="manual";}),
            new Sample("灯光",2,s=>{s.tab=2;s.color=1;}),
            new Sample("悬停颜色",2,s=>{s.tab=2;s.hot="color4";s.v.light=false;}),
            new Sample("精调离线",2,s=>s.v=new Readings()),
            new Sample("设备管理",3),
            new Sample("管理悬停",3,s=>{s.hot="show0";s.mask=13;}),
            new Sample("鼠标详情",4), new Sample("键盘详情",5), new Sample("耳机详情",6),
            new Sample("耳机静音",6,s=>s.dev.mute=true)
        };

        private static void Check(bool ok,string description)
        {
            if (!ok) throw new Exception("界面检查失败：" + description);
        }
        private static Bitmap Capture(Sample sample,bool day,float scale)
        {
            var scene=sample.Make(day);
            var img=scene.Render(scale,sample.Progress);
            frames++;
            string label=sample.Title + " " + (day?"浅色":"深色") + " ×" + scale;
            var p=sample.Progress;
            Check(img.Width==Math.Ceiling((Scene.Mini+(Scene.Width-Scene.Mini)*p+12)*scale) &&
                  img.Height==Math.Ceiling((36+(scene.Height-36)*p+12)*scale),label+" 尺寸和阴影留白不匹配");
            Check(img.GetPixel(img.Width/2,img.Height/2).A==255 && img.GetPixel(0,0).A==0,label+" 背景或透明通道异常");
            if (p==0) Check(scene.hits.Count==0,label+" 收起后仍保留操作");
            if (sample.Progress==1)
            {
                Check(img.Width>=Math.Floor(Scene.Width*scale) && img.Height>=Math.Floor(scene.Height*scale),
                      label+" 输出尺寸过小");
                foreach (var entry in scene.hits)
                {
                    var r=entry.Value;
                    Check(r.X>=0 && r.Y>=0 && r.Right<=Scene.Width && r.Bottom<=scene.Height &&
                          r.Width>0 && r.Height>0,label+" 热区越界 "+entry.Key+" "+r);
                    string actual=scene.Hit(r.X+r.Width/2,r.Y+r.Height/2);
                    Check(actual==entry.Key,label+" 点击 "+entry.Key+" 实际得到 "+actual);
                    probes++;
                }
                Check(scene.Hit(-5,-5)=="" && scene.Hit(Scene.Width+10,scene.Height+10)=="",label+" 窗口外误命中");
                if (scene.page==1)
                {
                    bool auto=scene.v.online && scene.v.on && (scene.v.cpu.HasValue||scene.v.gpu.HasValue);
                    string[] allowed=auto? new[]{"fold","main","quiet","power"} : new[]{"fold","main"};
                    Check(new HashSet<string>(scene.hits.Keys).SetEquals(allowed),label+" 快捷页多余或缺少操作："+String.Join(",",scene.hits.Keys));
                }
                if (scene.page==0)
                {
                    for (int i=0;i<4;i++)
                        Check(scene.hits.ContainsKey("device"+i)==((scene.mask&(1<<i))!=0),label+" 隐藏设备命中错误");
                }
                if (scene.page==2 && !scene.v.online)
                    Check(scene.hits.Keys.All(k=>k=="fold" || k=="back" || k.StartsWith("tab")),label+" 断开后有设备写入按钮");
                checkedStates++;
            }
            return img;
        }

        private static void Text(Graphics g,string s,float x,float y,int px,Color colour,bool strong=false,bool right=false)
        {
            using(var f=new Font("Microsoft YaHei UI",px,strong?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var b=new SolidBrush(colour))
            using(var fmt=new StringFormat(StringFormat.GenericTypographic) {
                Alignment=right?StringAlignment.Far:StringAlignment.Near,LineAlignment=StringAlignment.Center
            })
            {
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.DrawString(s,f,b,new PointF(x,y),fmt);
            }
        }
        private static void Contact()
        {
            var shots=new List<Bitmap>();
            try
            {
                foreach (Sample sample in Samples)
                    for (int i=0;i<2;i++) shots.Add(Capture(sample,i==1,1));
                int width=shots.Max(x=>x.Width)+22, height=52;
                for (int i=0;i<shots.Count;i+=2) height+=Math.Max(shots[i].Height,shots[i+1].Height)+14;
                using (var sheet=new Bitmap(130+2*width,height,PixelFormat.Format32bppArgb))
                using (var g=Graphics.FromImage(sheet))
                {
                    var ink=Color.FromArgb(54,67,82);
                    g.Clear(Color.FromArgb(216,225,235));
                    Text(g,"轻屿 · 模拟数据",14,24,13,ink,true);
                    Text(g,"深色外观",130+width/2-30,24,14,ink,true);
                    Text(g,"浅色外观",130+width*3/2-30,24,14,ink,true);
                    int y=48;
                    for (int i=0;i<Samples.Length;i++)
                    {
                        int h=Math.Max(shots[2*i].Height,shots[2*i+1].Height);
                        Text(g,Samples[i].Title,14,y+h/2,13,ink,true);
                        for (int k=0;k<2;k++)
                        {
                            var img=shots[2*i+k];
                            g.DrawImageUnscaled(img,130+k*width+(width-img.Width)/2,y+(h-img.Height)/2);
                        }
                        y+=h+14;
                    }
                    sheet.Save(Path.Combine(Output,"contact.png"),ImageFormat.Png);
                }
            }
            finally { foreach (var img in shots) img.Dispose(); }
        }

        private static void First()
        {
            using (var mini=Capture(Folded,false,2))
            using (var quick=Capture(Quick,false,2))
            using (var menu=Capture(Home,false,2))
            {
                var pics=new[]{mini,quick,menu};
                int w=pics.Max(p=>p.Width)+132;
                int h=pics.Sum(p=>p.Height)+294;
                using (var sheet=new Bitmap(w,h,PixelFormat.Format32bppArgb))
                using (var g=Graphics.FromImage(sheet))
                using (var background=new LinearGradientBrush(new Point(0,0),new Point(w,h),
                    Color.FromArgb(235,242,249),Color.FromArgb(206,220,236)))
                {
                    g.FillRectangle(background,0,0,w,h);
                    Text(g,"轻屿",79,67,38,Color.FromArgb(34,54,77),true);
                    Text(g,"设备岛",178,70,25,Color.FromArgb(76,98,123));
                    Text(g,"模拟数据",w-79,70,22,Color.FromArgb(69,91,116),false,true);
                    int top=127;
                    foreach (var image in pics)
                    {
                        g.DrawImageUnscaled(image,(w-image.Width)/2,top);
                        top+=image.Height+48;
                    }
                    sheet.Save(Path.Combine(Output,"first.png"),ImageFormat.Png);
                }
            }
        }

        public static void Main()
        {
            Directory.CreateDirectory(Output);
            Contact();
            First();
            foreach (Sample sample in Samples)
                foreach(bool day in new[]{false,true})
                    foreach(float scale in new[]{1.5f,2f})
                        using(Capture(sample,day,scale)) {}
            Console.WriteLine("离屏渲染 {0} 帧；展开状态 {1} 组；控制区中心命中 {2} 次。",frames,checkedStates,probes);
        }
    }
}
