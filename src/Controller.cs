using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Web.Script.Serialization;

namespace QingYu
{
    public sealed class Command
    {
        public string cmd { get; set; }
        public int? connection { get; set; }
        public int? limit { get; set; }
        public int? rpm { get; set; }
        public int? gear { get; set; }
        public int? profile { get; set; }
        public int? rgb { get; set; }
        public int? brightness { get; set; }
        public int[] delta { get; set; }
    }

    // 单独一组曲线只对对应供电生效。只保存用户的调整，不写硬件原档。
    sealed class Tuning
    {
        readonly string file;
        readonly int[][] offsets = new int[6][];
        public Tuning(string path)
        {
            file = path;
            for(int i=0;i<6;i++) offsets[i] = new int[5];
            if(path==null || !File.Exists(path)) return;
            try {
                var data = new JavaScriptSerializer().Deserialize<int[][]>(File.ReadAllText(path));
                if(data==null || data.Length!=6) return;
                for(int i=0;i<6;i++)
                    if(Valid(i%2, i<2?2700:i<4?3300:4000, data[i])) offsets[i]=data[i];
            } catch(Exception) { Warning="曲线文件异常，使用原厂曲线"; }
        }
        public string Warning="";
        static int Slot(int k,int cap) {return (cap>=4000?4:cap>=3300?2:0)+k;}
        public int[] Get(int k,int cap) { return offsets[Slot(k,cap)]; }
        public static int[] Base(int k,int cap) {
            var curve=FanCurve.Profile(k,cap,false);
            return FanCurve.Degrees.Select(t=>curve[t]).ToArray();
        }
        public static bool Valid(int k,int cap,int[] delta) {
            if(delta==null || delta.Length!=5 || k<0 || k>1) return false;
            int[] b=Base(k,cap);
            int last=1300;
            for(int i=0;i<5;i++) {
                if(delta[i]<-600 || delta[i]>600) return false;
                int value=b[i]+delta[i];
                if(value<last || value>cap) return false;
                last=value;
            }
            return true;
        }
        public void Apply(int k,int cap,int[] delta) {
            offsets[Slot(k,cap)]=(int[])delta.Clone();
            if(file==null) return;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string tmp=file+".tmp";
                File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(offsets),new UTF8Encoding(false));
                if(File.Exists(file)) File.Replace(tmp,file,null); else File.Move(tmp,file);
                Warning="";
            } catch(Exception) { Warning="曲线仅本次生效，未能保存"; }
        }
    }

    sealed class Controller : IDisposable
    {
        readonly object gate = new object();
        readonly Cooler device;
        readonly Tuning tuning;
        readonly FanCurve curve=new FanCurve();
        readonly Func<bool> officialRunning;
        readonly Stopwatch time=Stopwatch.StartNew();
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        Thread worker, thermals;
        volatile Heat heat=new Heat();
        long sampled=-10000;
        long seen=-10000, retry, lastSend;
        int connection=Guid.NewGuid().GetHashCode(), fixedRpm, requested, conflicts;
        DeviceState state;
        string mode="monitor", warning="";
        bool closing;
        public Controller(Cooler cooler, string path, Func<bool> check) {
            device=cooler; tuning=new Tuning(path); officialRunning=check;
        }
        public void Start() {
            thermals=new Thread(SampleLoop){IsBackground=true};
            worker=new Thread(WorkLoop){IsBackground=true};
            thermals.Start(); worker.Start();
        }
        public void Sample(Heat h) {
            heat=h; Interlocked.Exchange(ref sampled,time.ElapsedMilliseconds);
        }
        void SampleLoop() {
            using(var reader=new ThermalReader()) {
                do {
                    try { Sample(reader.Read(true)); }
                    catch(Exception) { Sample(new Heat()); }
                } while(!stop.WaitOne(2100));
            }
        }
        void WorkLoop() {
            do {
                try { Tick(); }
                catch(Exception) { lock(gate) { Offline(); warning="连接中断，正在重试"; } }
            } while(!stop.WaitOne(800));
        }
        Heat Recent {
            get {return time.ElapsedMilliseconds-Interlocked.Read(ref sampled)<6500?heat:new Heat();}
        }
        bool Online {get { return state!=null && device.Connected && time.ElapsedMilliseconds-seen<3000; }}
        int Limit {get {return state==null || state.MaxRpm<=0?2700:state.MaxRpm;}}
        bool Driving {get {return mode=="quiet" || mode=="power" || mode=="fixed";}}
        void Offline() {
            device.Dispose(); state=null; ++connection;
            mode="monitor"; conflicts=0; curve.Reset(); retry=time.ElapsedMilliseconds+2500;
        }
        int? Demand(int profile,int[] diff) {
            Heat h=Recent;
            if(diff.All(i=>i==0)) return curve.Automatic(profile,h.Cpu,h.Gpu,Limit,DateTime.UtcNow);
            int[] b=Tuning.Base(profile,Limit);
            for(int i=0;i<b.Length;i++) b[i]+=diff[i];
            return curve.Next(b,h.Cpu,h.Gpu,Limit,DateTime.UtcNow);
        }
        void Drop(string reason,bool release) {
            if(release) device.ReleaseControl();
            else device.Dispose(); // 物理按键或其他主机已接管，不再写入。
            mode="monitor"; conflicts=0; warning=reason; curve.Reset();
        }
        bool Set(int rpm) {
            if(!device.SetRpm(rpm)) {
                string why=device.Error;
                Drop(why??"未能切换模式",false);
                return false;
            }
            requested=rpm; lastSend=time.ElapsedMilliseconds;
            return true;
        }
        public void Tick() {
            lock(gate) {
                if(closing) return;
                long now=time.ElapsedMilliseconds;
                if(!device.Connected) {
                    if(now<retry) return;
                    if(!device.Connect()) { retry=now+3200; return; }
                    ++connection; state=null; mode="monitor"; warning="";
                }
                DeviceState next=device.ReadStatus();
                if(next==null) {
                    if(!device.Connected || (state!=null && !Online)) Offline();
                    return;
                }
                state=next; seen=time.ElapsedMilliseconds;
                if(mode=="manual" && (!state.PowerOn || state.Smart)) mode="monitor";
                if(!Driving) return;
                if(!state.PowerOn || (!state.Smart && seen-lastSend>=550)) {
                    Drop("已切回设备控制",false); return;
                }
                if(state.Smart && state.TargetRpm!=requested && seen-lastSend>=550) {
                    if(++conflicts>=3) {Drop("转速由其他程序设置，已停止调速",false);return;}
                } else conflicts=0;
                int k=mode=="power"?1:0;
                int? rpm=mode=="fixed"?(int?)Math.Min(fixedRpm,Limit):Demand(k,tuning.Get(k,Limit));
                if(!rpm.HasValue) { Drop("温度不可用，已恢复设备档位",true);return; }
                Set(rpm.Value);
            }
        }
        public string Caption() {
            if(!Monitor.TryEnter(gate,5)) return null;
            try {
                if(!Online) return "轻屿 · 等待 BS2 Pro";
                return "BS2 Pro · "+state.Rpm+" 转/分 · "+
                    (mode=="quiet"?"自动静音":mode=="power"?"自动性能":mode=="monitor"?"仅监看":mode=="manual"?"手动档":"固定转速");
            } finally { Monitor.Exit(gate); }
        }
        string Snapshot(string message) {
            bool ok=Online;
            var h=Recent;
            int cap=Limit;
            return new JavaScriptSerializer().Serialize(new {
                schema=1, connection=connection, online=ok, on=ok&&state.PowerOn,
                rpm=ok?(int?)state.Rpm:null,target=ok?(int?)state.TargetRpm:null,
                gear=ok?state.Gear:0, smart=ok&&state.Smart, light=ok?state.LightOn:null,
                mode=ok?mode:"monitor",limit=cap, supply=ok?state.Supply:null,
                cpu=h.Cpu, gpu=h.Gpu, notice=warning.Length>0?warning:tuning.Warning,
                profiles=new[]{Tuning.Base(0,cap),Tuning.Base(1,cap)},
                tunes=new[]{tuning.Get(0,cap),tuning.Get(1,cap)},result=message
            });
        }
        public string Status() {
            if(!Monitor.TryEnter(gate,1200)) return "{\"busy\":true}";
            try {return Snapshot("");} finally {Monitor.Exit(gate);}
        }
        public string Control(string raw) {
            Command c;
            try { c=new JavaScriptSerializer {RecursionLimit=5,MaxJsonLength=8192}.Deserialize<Command>(raw); }
            catch(Exception) { return "{\"error\":\"格式错误\"}"; }
            if(!Monitor.TryEnter(gate,300)) return "{\"error\":\"上个操作尚未完成\"}";
            try {
                if(closing||!Online||c==null||c.connection!=connection||c.limit!=Limit)
                    return Snapshot("设备状态已变，请刷新后再试");
                return Snapshot(Execute(c));
            } finally {Monitor.Exit(gate);}
        }
        string Execute(Command c) {
            if(c.cmd=="release") {
                if(!device.ReleaseControl()) return "设备暂未确认，请重试";
                mode="monitor"; warning=""; conflicts=0; curve.Reset();
                return "已停止软件调速";
            }
            if(!state.PowerOn) return "请先打开散热器";
            if(c.cmd=="on" || c.cmd=="off" || c.cmd=="color") {
                bool ok;
                if(c.cmd=="color") {
                    if(!(c.rgb>=0&&c.rgb<=0xffffff&&c.brightness>=10&&c.brightness<=100)) return "灯光参数无效";
                    int rgb=c.rgb.Value;
                    ok=device.SetColor((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb,c.brightness.Value);
                } else ok=device.SetLight(c.cmd=="on");
                if(!ok) return "灯光设置未确认";
                state.LightOn=c.cmd!="off";
                return "灯光已更新";
            }
            if(!Driving && state.Smart && officialRunning()) return "请先退出飞智空间站，再选择模式";
            if(c.cmd=="gear" && c.gear>=1 && c.gear<=4) {
                if(!device.SetGear(c.gear.Value)) return "设备未确认切档，请检查供电";
                mode="manual"; state.Gear=c.gear.Value; state.Smart=false;
            } else if(c.cmd=="fixed" && c.rpm>=1300 && c.rpm<=Limit) {
                if(!Set(c.rpm.Value)) return warning;
                fixedRpm=c.rpm.Value; mode="fixed"; state.TargetRpm=requested;
            } else if(c.cmd=="quiet" || c.cmd=="power" || c.cmd=="tune") {
                bool tune=c.cmd=="tune";
                int k=tune?c.profile.GetValueOrDefault(-1):c.cmd=="quiet"?0:1;
                int[] delta=tune?c.delta:tuning.Get(k,Limit);
                if(!Tuning.Valid(k,Limit,delta)) return "请检查曲线范围和顺序";
                curve.Reset();
                int? rpm=Demand(k,delta);
                if(!rpm.HasValue) return "暂时读不到温度";
                if(!Set(rpm.Value)) return warning;
                mode=k==0?"quiet":"power";
                state.TargetRpm=requested;
                if(tune) tuning.Apply(k,Limit,delta);
            } else return "指令或转速范围无效";
            conflicts=0; warning="";
            return tuning.Warning.Length>0?tuning.Warning:mode=="quiet"?"已切换至自动静音":
                mode=="power"?"已切换至自动性能":mode=="manual"?"已切换到设备 "+state.Gear+" 档":"已设置固定转速";
        }
        public void Dispose() {
            stop.Set();
            lock(gate) {
                if(closing) return;
                closing=true;
                try {device.ReleaseControl();} finally {device.Dispose();}
            }
            if(worker!=null) worker.Join(1000);
            if(thermals!=null) thermals.Join(1200);
        }
    }
}
