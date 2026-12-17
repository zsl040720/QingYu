using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace QingYu
{
    // 内置调用 → 控制器 → 真实协议编解码 → 纯内存 HID。没有连接实体设备的入口。
    internal static class ControllerChecks
    {
        sealed class Pad : ICoolerLink
        {
            public int InputSize { get { return 25; } }
            public int OutputSize { get { return 25; } }
            public int Target = 1700, Gear = 1, Supply = 6;
            public bool Smart, Light, Broken, Power = true;
            public readonly List<byte[]> Sent = new List<byte[]>();
            readonly Queue<byte[]> pending = new Queue<byte[]>();
            public void Dispose() { Broken = true; }
            public int Writes { get { return Sent.Count(r => r[3] != 0x45); } }
            public int Count(int command) { return Sent.Count(r => r[3] == command); }
            void Push(byte cmd, params byte[] data)
            {
                byte[] report = CoolerProtocol.Pack(25, cmd, data);
                report[0] = 1;
                pending.Enqueue(report);
            }
            public void Pulse()
            {
                byte flags = (byte)((Supply << 4) | 8 | ((Gear - 1) << 1) | (Power ? 0 : 1));
                Push(0xef, flags, (byte)(Smart ? 5 : 4), 5, 0xa4, 6, (byte)Target, (byte)(Target >> 8));
            }
            public int Receive(byte[] buffer, int waitMs)
            {
                if (Broken) throw new IOException("模拟断线");
                if (pending.Count == 0) return 0;
                pending.Dequeue().CopyTo(buffer, 0);
                return 25;
            }
            public void Send(byte[] report)
            {
                if (Broken) throw new IOException("模拟断线");
                Sent.Add(report);
                byte op = report[3];
                switch (op)
                {
                    case 0x45: Push(op, (byte)(Light ? 1 : 0)); return;
                    case 0x46: Light = report[5] != 0; break;
                    case 0x08: Gear = report[5]; Smart = false; Pulse(); break;
                    case 0x23: Smart = true; break;
                    case 0x24: Smart = false; break;
                    case 0x21: Target = report[5] | (report[6] << 8); break;
                }
                Push(op, 1);
            }
        }

        public sealed class View
        {
            public int connection { get; set; }
            public int limit { get; set; }
            public bool online { get; set; }
            public string mode { get; set; }
            public int? rpm { get; set; }
            public int? target { get; set; }
            public bool? light { get; set; }
            public int[][] tunes { get; set; }
            public string result { get; set; }
        }

        sealed class Demo : IDisposable
        {
            public Pad Pad = new Pad();
            public bool Official;
            public readonly Controller Core;
            public Demo(string profile = null)
            {
                Core = new Controller(new Cooler(() => Pad), profile, () => Official);
                Core.Sample(new Heat { Cpu = 70, Gpu = 50 });
            }
            public void Dispose() { Core.Dispose(); }
            public View Tick() { Pad.Pulse(); Core.Tick(); return Send(); }
            public View Send(Command cmd = null)
            {
                var json = new JavaScriptSerializer();
                return json.Deserialize<View>(cmd == null ? Core.Status() : Core.Control(json.Serialize(cmd)));
            }
        }

        static int passes;
        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException("集成验证失败：" + label);
            passes++;
        }
        static Command Cmd(View view, string action)
        {
            return new Command { cmd = action, connection = view.connection, limit = view.limit };
        }

        static void MonitorOnly()
        {
            var d = new Demo { Official = true };
            using (d)
            {
                Check(!d.Send().online, "首个心跳前离线");
                d.Pad.Smart = true;
                View s = d.Tick();
                Check(s.online && s.mode == "monitor" && s.rpm == 1700 && s.limit == 4000, "默认监看");
                Check(d.Send(Cmd(s, "power")).result.Contains("飞智空间站"), "已有软件控速时不接管");
                d.Send(Cmd(s, "release"));
                d.Official = false;
                d.Send(new Command { cmd = "quiet" });
                d.Send(new Command { cmd = "quiet", connection = s.connection });
                d.Pad.Supply = 4;
                Check(d.Tick().limit == 3300, "供电更新");
                d.Send(Cmd(s, "quiet"));
                Check(d.Pad.Writes == 0, "不完整或旧供电的操作被拒绝");
                d.Pad.Power = false;
                d.Send(Cmd(d.Tick(), "quiet"));
            }
            Check(d.Pad.Writes == 0, "只读启动、其他程序调速、关机与退出均不写入");
        }

        static void Modes()
        {
            using (var d = new Demo())
            {
                var s = d.Tick();
                var p = d.Pad;
                Check(d.Send(Cmd(s, "quiet")).mode == "quiet" && p.Target == 2700, "自动静音 70 度");
                Check(d.Send(Cmd(s, "power")).mode == "power" && p.Target == 3300, "自动性能 70 度");
                d.Core.Sample(new Heat { Gpu = 80 });
                s = d.Tick();
                Check(p.Target == 3500 && s.rpm == 1700, "仅 GPU 有效时调速，实测和目标区分");
                Check(p.Count(0x23) == 1, "同一次接管只进入一次实时控制");
                d.Core.Sample(new Heat());
                Check(d.Tick().mode == "monitor" && p.Count(0x24) == 1, "温度丢失恢复硬件");
                int before = p.Writes;
                Check(d.Send(Cmd(s, "quiet")).mode == "monitor" && p.Writes == before, "缺温度不启动自动");
                var fixedSpeed = Cmd(s, "fixed");
                fixedSpeed.rpm = 4001;
                d.Send(fixedSpeed);
                Check(p.Writes == before, "超限转速不写");
                fixedSpeed.rpm = 2200;
                Check(d.Send(fixedSpeed).mode == "fixed" && p.Target == 2200, "缺温度仍可定速");
                var manual = Cmd(s, "gear");
                manual.gear = 3;
                Check(d.Send(manual).mode == "manual" && p.Gear == 3 && !p.Smart, "人工切档");
                d.Tick();
                Check(d.Send(Cmd(s, "on")).light == true && p.Light, "开灯");
                var light = Cmd(s, "color");
                light.brightness = 65;
                light.rgb = 0x347abd;
                d.Send(light);
                var rgb = p.Sent.First(r => r[3] == 0x47);
                Check(rgb[11] == 65 && rgb[12] == 0x34 && rgb[13] == 0x7a && rgb[14] == 0xbd &&
                      p.Count(0x43) == 1, "纯色亮度与 RGB");
                var off = d.Send(Cmd(s, "off"));
                Check(off.light == false && !p.Light && off.mode == "manual", "关灯不改档位");
            }
        }

        static void Reconnect()
        {
            using (var d = new Demo())
            {
                var old = Cmd(d.Tick(), "power");
                d.Send(old);
                d.Pad.Broken = true;
                d.Core.Tick();
                var down = d.Send(old);
                Check(!down.online && down.rpm == null && down.mode == "monitor", "断线后不显示陈旧读数");
                d.Pad = new Pad();
                Thread.Sleep(2600);
                var fresh = d.Tick();
                Check(fresh.online && fresh.connection != old.connection && fresh.mode == "monitor", "重连不自动接管");
                d.Send(old);
                Check(d.Pad.Writes == 0, "断线前的命令无效");
                Check(d.Send(Cmd(fresh, "quiet")).mode == "quiet", "重新选择可调速");
            }
        }

        static void Curves()
        {
            string folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).FullName;
            if (!string.Equals(new DirectoryInfo(folder).Name, "check-core", StringComparison.OrdinalIgnoreCase))
                folder = Path.Combine(folder, "check-core");
            string file = Path.Combine(folder, "curve-" + Guid.NewGuid().ToString("N") + ".json");
            Command tune;
            var first = new Demo(file);
            using (var d = first)
            {
                tune = Cmd(d.Tick(), "tune");
                tune.profile = 0;
                tune.delta = new[] { 0, 0, 100, 0, 0 };
                var result = d.Send(tune);
                Check(result.mode == "quiet" && d.Pad.Target == 2800 && File.Exists(file), "曲线生效并保存");
                int before = d.Pad.Writes;
                tune.delta[2] = 601;
                d.Send(tune);
                Check(d.Pad.Writes == before, "越界曲线不应用");
            }
            Check(first.Pad.Count(0x24) == 1 && first.Pad.Broken, "退出时释放实时控制");
            using (var d = new Demo(file))
            {
                var s = d.Tick();
                Check(s.tunes[0][2] == 100 && s.tunes[1][2] == 0, "重启后恢复独立曲线");
                tune.delta[2] = 100;
                d.Send(tune);
                Check(s.mode == "monitor" && d.Pad.Writes == 0, "重启仅载入偏好，不自动接管");
                Check(d.Send(Cmd(s, "quiet")).target == 2800 && d.Pad.Target == 2800, "重新选择后套用保存的曲线");
                d.Pad.Supply = 4;
                Check(d.Tick().tunes[0][2] == 0, "不同供电的曲线隔离");
            }
        }

        static void PhysicalButton()
        {
            var d = new Demo();
            using (d)
            {
                d.Send(Cmd(d.Tick(), "quiet"));
                int before = d.Pad.Writes;
                d.Pad.Smart = false;
                d.Pad.Gear = 2;
                Thread.Sleep(610);
                Check(d.Tick().mode == "monitor" && before == d.Pad.Writes, "实体按键切档后停止下发转速");
            }
            Check(d.Pad.Count(0x24) == 0, "手动接管后退出不干预设备");
        }

        public static void Main()
        {
            MonitorOnly();
            Modes();
            Reconnect();
            Curves();
            PhysicalButton();
            Console.WriteLine("控制器集成检查通过 {0} 项：模拟 HID、模拟温度、独立曲线文件。", passes);
        }
    }
}
