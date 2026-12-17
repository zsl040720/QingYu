using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Threading.Tasks;

namespace QingYu {
    sealed class DeviceIsland : Form {
        readonly Controller controller;
        readonly DeviceIsland host;
        readonly Scene scene=new Scene();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QingYu","island.txt");
        DeviceIsland menu;
        volatile bool quitting;
        bool panel, moving, dragging, dirty=true, waiting, expanded;
        Point startCursor, startAnchor,anchor;
        float dpi=1, frame, from;
        long anim,inside=-1,outside=-1,ignore,toastUntil,lastPoll;
        int version;
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr h);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dc,ref Point pos,ref Size size,IntPtr src,
            ref Point origin,uint key,ref uint blend,int flags);
        protected override CreateParams CreateParams {
            get {
                var cp=base.CreateParams;
                cp.ExStyle|=0x80000|0x80;
                if(!panel)cp.ExStyle|=0x08000000;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation {get{return !panel;}}
        public DeviceIsland(Controller c): this(c,null){}
        DeviceIsland(Controller c,DeviceIsland parent) {
            controller=c;panel=parent!=null;host=parent??this;
            Text=panel?"轻屿 · 我的设备":"轻屿 · 设备岛";
            ShowInTaskbar=false;FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;AutoScaleMode=AutoScaleMode.None;
            TopMost=true;KeyPreview=true;Size=new Size(10,10);
            scene.page=panel?0:1;
            Rectangle r=Screen.PrimaryScreen.WorkingArea;
            if(panel) {
                scene.day=parent.scene.day;scene.mask=parent.scene.mask;scene.chart=parent.scene.chart;
                r=Screen.FromPoint(parent.anchor).WorkingArea;
                anchor=new Point(r.Left+r.Width/2,r.Top+r.Height/2-125);
            }else{
                bool other=false;
                foreach(var p in Process.GetProcessesByName("daozai")) {other=true;p.Dispose();}
                anchor=new Point(r.Left+(int)(r.Width*(other?0.74:0.50)),r.Top+3);
                LoadOptions();
            }
            Location=anchor;
            timer.Interval=60;
            timer.Tick+=delegate{Tick();};
        }
        void LoadOptions() {
            try {
                if(!File.Exists(file))return;
                string[] p=File.ReadAllLines(file);
                var pos=new Point(int.Parse(p[0]),int.Parse(p[1]));
                int mask=int.Parse(p[2]);
                if(mask>0&&mask<16)scene.mask=mask;
                if(Screen.FromPoint(pos).WorkingArea.Contains(pos))anchor=pos;
                scene.day=p[3]=="1";scene.chart=p[4]=="1";
            } catch(Exception) {}
        }
        void SaveOptions() {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string tmp=file+".new";
                File.WriteAllLines(tmp,new[]{anchor.X.ToString(),anchor.Y.ToString(),scene.mask.ToString(),scene.day?"1":"0",scene.chart?"1":"0"});
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            }catch(Exception){ Notify("位置与外观未能保存"); }
        }
        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            try {dpi=Math.Max(1f,GetDpiForWindow(Handle)/96f);}catch(EntryPointNotFoundException){}
            if(!panel) {
                new Thread(Poll){IsBackground=true,Name="设备状态"}.Start();
                new Thread(ReadDevices){IsBackground=true,Name="外设信息"}.Start();
            }
            Render();timer.Start();
        }
        void Post(Action a) {
            if(quitting||!IsHandleCreated)return;
            try {BeginInvoke((Action)delegate{if(!quitting)a();});}catch(InvalidOperationException){}
        }
        void Poll() {
            while(!quitting) {
                try {
                    int tick=Volatile.Read(ref version);
                    var s=new JavaScriptSerializer().Deserialize<Readings>(controller.Status());
                    if(s!=null&&s.schema==1)Post(delegate{ if(tick==version)Publish(s); });
                }catch(Exception){}
                Thread.Sleep(1050);
            }
        }
        void Publish(Readings v) {
            var old=scene.v;
            scene.v=v;dirty=true;
            if(menu!=null&&!menu.IsDisposed) {
                menu.scene.v=v;menu.dirty=true;
                if(menu.scene.page==2&&(old.connection!=v.connection||old.limit!=v.limit||old.online!=v.online))menu.InitFine();
            }
        }
        void ReadDevices(){
            using(var p=new Peripherals())
            using(var mouse=new MouseBattery()) {
                while(!quitting) {
                    var d=new Devices();
                    try{p.Read();d.keyboard=p.KeyboardReceiver;d.keyBattery=p.KeyboardBattery;d.razer=p.RazerSoundCard;d.receiver=p.LogitechReceiver;}catch(Exception){}
                    if(d.razer)try{d.volume=RazerAudio.Read(out d.mute);}catch(Exception){}
                    if(d.receiver)try{
                        d.battery=mouse.Read();d.mouse=mouse.Online;d.charging=mouse.Charging;
                        if(!String.IsNullOrEmpty(mouse.Model))d.name=mouse.Model;
                    }catch(Exception){}
                    Post(delegate {scene.dev=d;if(menu!=null){menu.scene.dev=d;menu.dirty=true;}});
                    Thread.Sleep(10000);
                }
            }
        }
        public void Reveal() {
            if(!Visible)Show();
            ignore=0;outside=-1;inside=-1;
            Expand(true);
            outside=clock.ElapsedMilliseconds+1700;
            timer.Start();dirty=true;
        }
        void Expand(bool yes) {
            if(yes==expanded)return;
            expanded=yes;from=frame;anim=clock.ElapsedMilliseconds;timer.Interval=15;dirty=true;
        }
        void Tick() {
            if(!Visible||quitting)return;
            long now=clock.ElapsedMilliseconds;
            if(now>=toastUntil && scene.toast!=""){scene.toast="";dirty=true;}
            if(!panel && !moving) {
                var p=Cursor.Position;
                var rc=Bounds;
                rc.Inflate(expanded?8:3,expanded?7:4);
                if(now>ignore && rc.Contains(p)) {
                    outside=-1;
                    if(inside<0)inside=now;
                    if(now-inside>=80 && !expanded && Control.MouseButtons==MouseButtons.None)Expand(true);
                } else {
                    inside=-1;
                    if(outside<0)outside=now;
                    if(now-outside>360 && expanded && !waiting && scene.toast=="")Expand(false);
                }
                float goal=expanded?1:0;
                if(frame!=goal) {
                    float t=Math.Min(1f,(now-anim)/(expanded?230f:184f));
                    frame=t==1?goal:goal+(from-goal)*(1-t)*(1-t)*(1-t);
                    dirty=true;
                    if(t==1){timer.Interval=50;UpdateHover();}
                }
            }
            if(now-lastPoll>=1800) {
                lastPoll=now;
                if(!Screen.FromPoint(anchor).WorkingArea.Contains(anchor))dirty=true;
            }
            if(dirty)Render();
        }
        void Render(){
            if(!IsHandleCreated||!Visible||quitting)return;
            dirty=false;
            using(Bitmap bmp=scene.Render(dpi,frame)) {
                var area=Screen.FromPoint(anchor).WorkingArea;
                int x=Math.Max(area.Left,Math.Min(area.Right-bmp.Width,anchor.X-bmp.Width/2));
                int y=Math.Max(area.Top,Math.Min(area.Bottom-bmp.Height,anchor.Y));
                var pos=new Point(x,y);var size=bmp.Size;var source=Point.Empty;
                IntPtr dc=GetDC(IntPtr.Zero),src=CreateCompatibleDC(dc);
                IntPtr image=bmp.GetHbitmap(Color.FromArgb(0)),was=SelectObject(src,image);
                try {
                    uint blend=0x01ff0000;
                    if(!UpdateLayeredWindow(Handle,dc,ref pos,ref size,src,ref source,0,ref blend,2))dirty=true;
                } finally {SelectObject(src,was);DeleteObject(image);DeleteDC(src);ReleaseDC(IntPtr.Zero,dc);}
            }
        }
        string Target(Point pt) {
            if(!panel&&frame<1)return "";
            return scene.Hit(pt.X/dpi-6,pt.Y/dpi-6);
        }
        void UpdateHover(){
            var hover=Target(PointToClient(Cursor.Position));
            if(scene.hot!=hover) {
                scene.hot=hover;Cursor=hover!=""?Cursors.Hand:Cursors.Default;dirty=true;
            }
        }
        protected override void OnMouseMove(MouseEventArgs e){
            base.OnMouseMove(e);
            if(moving) {
                var p=Cursor.Position;
                int dx=p.X-startCursor.X,dy=p.Y-startCursor.Y;
                if(Math.Abs(dx)+Math.Abs(dy)>4)dragging=true;
                if(dragging){
                    anchor=new Point(startAnchor.X+dx,startAnchor.Y+dy);
                    Render();
                }
            } else UpdateHover();
        }
        protected override void OnMouseLeave(EventArgs e){
            base.OnMouseLeave(e);scene.hot="";dirty=true;
        }
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);
            if(e.Button==MouseButtons.Right&&!panel){Hide();timer.Stop();return;}
            if(e.Button!=MouseButtons.Left)return;
            scene.down=Target(e.Location);Capture=true;
            moving=scene.down=="" && (!panel||e.Y/dpi<51);
            dragging=false;startCursor=Cursor.Position;
            startAnchor=new Point(Left+Width/2,Top);
            dirty=true;
        }
        protected override void OnMouseUp(MouseEventArgs e){
            base.OnMouseUp(e);
            string key=scene.down;scene.down="";moving=false;Capture=false;dirty=true;
            if(e.Button!=MouseButtons.Left)return;
            if(dragging){anchor=new Point(Left+Width/2,Top);if(!panel)SaveOptions();dragging=false;return;}
            if(key!=Target(e.Location))return;
            if(key==""&&!panel)Expand(true);
            else if(key!="")Act(key);
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            base.OnMouseCaptureChanged(e);
            if(!Capture&&Control.MouseButtons!=MouseButtons.None){moving=dragging=false;scene.down="";dirty=true;}
        }
        void Notify(string text) {
            scene.toast=text??"";toastUntil=clock.ElapsedMilliseconds+3000;dirty=true;
        }
        void OpenMenu() {
            if(menu==null||menu.IsDisposed)menu=new DeviceIsland(controller,this);
            menu.scene.v=scene.v;menu.scene.dev=scene.dev;
            menu.scene.page=0;menu.scene.hot="";menu.dirty=true;
            if(!menu.Visible)menu.Show();
            menu.timer.Start();menu.Activate();menu.BringToFront();
            HideQuick();
        }
        void HideQuick() {
            if(panel){Hide();timer.Stop();return;}
            ignore=clock.ElapsedMilliseconds+550;Expand(false);
        }
        void InitFine(){
            var s=scene;var v=s.v;
            s.which=v.mode=="power"?1:0;
            s.point=2;s.tab=0;
            s.fixedRpm=Math.Max(1300,Math.Min(v.limit,v.target??1800));
            s.delta=v.tunes==null?new int[5]:(int[])v.tunes[s.which].Clone();
        }
        void Act(string key) {
            var s=scene;
            s.toast="";
            if(key=="fold"){HideQuick();return;}
            if(!panel){
                if(key=="main")OpenMenu();
                else if(key=="quiet"||key=="power")Send(new Command{cmd=key});
                return;
            }
            if(key=="back"){s.page=0;return;}
            if(key=="settings"){s.page=3;return;}
            if(key.StartsWith("device")){
                int i=key[6]-'0';s.page=i==3?2:i+4;
                if(i==3)InitFine();
                return;
            }
            if(s.page==3) {
                if(key.StartsWith("show")) {
                    int mask=s.mask^(1<<(key[4]-'0'));
                    if(mask==0){Notify("至少保留一台设备");return;}
                    s.mask=mask;
                }
                if(key=="theme")s.day=!s.day;
                if(key=="chart")s.chart=!s.chart;
                if(key=="center"){
                    var r=Screen.FromPoint(host.anchor).WorkingArea;
                    host.anchor=new Point(r.Left+r.Width/2,r.Top+3);
                }
                host.scene.mask=s.mask;host.scene.day=s.day;host.scene.chart=s.chart;host.dirty=true;
                host.SaveOptions();return;
            }
            if(s.page!=2)return;
            if(key.StartsWith("tab")){s.tab=key[3]-'0';return;}
            if(!s.v.online||s.v.tunes==null){Notify("等待设备连接");return;}
            if(key.StartsWith("edit")){s.which=key[4]-'0';s.delta=(int[])s.v.tunes[s.which].Clone();return;}
            if(key.StartsWith("point")){s.point=key[5]-'0';return;}
            if(key.StartsWith("color")&&key.Length==6){s.color=key[5]-'0';return;}
            if(key=="reset"){s.delta=new int[5];Notify("已还原预览，点击启动并应用后生效");return;}
            if(key=="plus"||key=="minus"){
                int sign=key=="plus"?1:-1;
                if(s.tab==0){
                    s.delta[s.point]+=50*sign;
                    if(!Tuning.Valid(s.which,s.v.limit,s.delta)){
                        s.delta[s.point]-=50*sign;Notify("已到相邻温度点或本档转速边界");
                    }
                }else if(s.tab==1)s.fixedRpm=Math.Min(s.v.limit,Math.Max(1300,s.fixedRpm+50*sign));
                else s.brightness=Math.Min(100,Math.Max(10,s.brightness+10*sign));
                return;
            }
            var c=new Command{cmd=key};
            if(key.StartsWith("gear")){c.cmd="gear";c.gear=key[4]-'0';}
            else if(key=="tune"){c.profile=s.which;c.delta=(int[])s.delta.Clone();}
            else if(key=="fixed")c.rpm=s.fixedRpm;
            else if(key=="color"){c.rgb=Scene.Swatch(s.color);c.brightness=s.brightness;}
            else if(key!="on"&&key!="off"&&key!="release")return;
            Send(c);
        }
        void Send(Command c) {
            if(host.waiting){Notify("上一项设置正在应用");return;}
            c.connection=scene.v.connection;c.limit=scene.v.limit;
            host.waiting=true;Notify("正在等待设备确认…");
            Task.Run(delegate{
                Readings result=null;
                try {
                    var json=new JavaScriptSerializer();
                    result=json.Deserialize<Readings>(controller.Control(json.Serialize(c)));
                }catch(Exception){}
                host.Post(delegate{
                    host.waiting=false;
                    if(result!=null&&result.schema==1) {
                        host.version++;
                        host.Publish(result); Notify(result.result);
                    }else Notify("设备暂未确认，请稍后重试");
                });
            });
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            if(e.KeyCode==Keys.Escape) {
                if(panel&&scene.page!=0){scene.page=0;dirty=true;}
                else HideQuick();
                e.Handled=true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnFormClosing(FormClosingEventArgs e) {
            if(panel&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;HideQuick();}
            base.OnFormClosing(e);
        }
        protected override void Dispose(bool disposing) {
            quitting=true;
            if(disposing){timer.Dispose();if(menu!=null)menu.Dispose();}
            base.Dispose(disposing);
        }
    }
}
