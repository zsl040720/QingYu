using System;
using System.Diagnostics;
using System.IO;

namespace QingYu
{
    internal static class DeviceChecks
    {
        private static void Main(string[] args)
        {
            TestOffline();
            if (Array.IndexOf(args, "--listen") >= 0) Listen();
            if (Array.IndexOf(args, "--query") >= 0)
            {
                using (Cooler cooler = new Cooler())
                {
                    if (!cooler.Connect()) throw new IOException(cooler.Error);
                    for (int i = 0; i < 4; i++)
                    {
                        Stopwatch t = Stopwatch.StartNew();
                        DeviceState s = cooler.ReadStatus();
                        if (s == null) Console.WriteLine("等待上报：" + cooler.Error);
                        else Console.WriteLine("耗时 {0} ms，实际 {1}，目标 {2}，档位 {3}，实时 {4}，最大 {5}，灯带 {6}",
                            t.ElapsedMilliseconds, s.Rpm, s.TargetRpm, s.Gear, s.Smart, s.MaxRpm, s.LightOn);
                        System.Threading.Thread.Sleep(800);
                    }
                }
            }
        }

        private sealed class FakeHid : ICoolerLink
        {
            public int InputSize { get { return 25; } }
            public int OutputSize { get { return 25; } }
            public int Deny, FailBlock = -1;
            public bool NoChange, Offline, Disposed;
            public System.Collections.Generic.List<byte[]> Sent = new System.Collections.Generic.List<byte[]>();
            private System.Collections.Generic.Queue<byte[]> queue = new System.Collections.Generic.Queue<byte[]>();

            public void Dispose() { Disposed = true; }

            public void Queue(byte cmd, params byte[] payload)
            {
                byte[] frame = CoolerProtocol.Pack(25, cmd, payload);
                frame[0] = 1;
                queue.Enqueue(frame);
            }

            public int Receive(byte[] buffer, int waitMs)
            {
                if (Offline) throw new IOException("连接已中断");
                if (queue.Count == 0) return 0;
                Buffer.BlockCopy(queue.Dequeue(), 0, buffer, 0, 25);
                return 25;
            }

            public void Send(byte[] report)
            {
                Sent.Add(report);
                byte cmd = report[3];
                if (cmd == Deny || (cmd == 0x47 && report[5] == FailBlock))
                {
                    Queue(cmd, 5);
                    return;
                }
                if (cmd == 0x08)
                {
                    int gear = NoChange ? 1 : report[5];
                    Queue(0xEF, (byte)(0x68 + (gear - 1) * 2), 4, 5, 0x80, 0x0C, 0x14, 0x05);
                }
                if (cmd == 0x45) Queue(cmd, 0);
                else if (cmd == 0x23) Queue(cmd, 3);
                else if (cmd == 0x24) Queue(cmd, 2);
                else Queue(cmd, 1);
            }
        }

        private static int passes;
        private static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            passes++;
        }

        private static Cooler Ready(FakeHid fake)
        {
            Cooler c = new Cooler(delegate { return fake; });
            if (!c.Connect()) throw new IOException(c.Error);
            fake.Queue(0xEF, 0x6A, 4, 5, 0x80, 0x0C, 0x14, 0x05);
            if (c.ReadStatus() == null) throw new IOException("模拟状态读取失败");
            return c;
        }

        private static void TestOffline()
        {
            const string target = @"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&0137d7_pid&1002_rev&0110";
            Check(CoolerHid.Matches(target.ToUpperInvariant()), "合法蓝牙路径");
            Check(!CoolerHid.Matches(target.Replace("1002", "1001")) &&
                  !CoolerHid.Matches(target.Replace("37d7", "1234")) &&
                  !CoolerHid.Matches(target.Replace("1002", "10021")), "拒绝其他产品与厂商");

            byte[] raw = { 1, 0x5A, 0xA5, 0xEF, 0x0B, 0x68, 5, 5, 0xC4, 9, 0x8D, 0x0F, 0xA1, 1, 0x77 };
            byte cmd;
            byte[] p;
            Check(CoolerProtocol.Unpack(raw, raw.Length, out cmd, out p) && cmd == 0xEF, "公开样本校验");
            DeviceState status = CoolerProtocol.Decode(p);
            Check(status.Rpm == 2500 && status.TargetRpm == 3981 && status.Smart && status.Gear == 1 &&
                  status.MaxRpm == 4000 && status.LightOn == null && status.PowerOn, "转速小端序与档位");
            Check(!CoolerProtocol.Unpack(raw, raw.Length - 1, out cmd, out p), "截断的数据");
            raw[7] ^= 1;
            Check(!CoolerProtocol.Unpack(raw, raw.Length, out cmd, out p), "错误校验和");
            Check(CoolerProtocol.Decode(new byte[6]) == null, "状态不足七字节");
            Check(CoolerProtocol.Decode(new byte[] {0x4C,4,0,0,0,0,0}).MaxRpm == 3300 &&
                  CoolerProtocol.Decode(new byte[] {0x2A,4,0,0,0,0,0}).MaxRpm == 2760 &&
                  CoolerProtocol.Decode(new byte[7]).MaxRpm == 0, "区分三种供电能力与未知值");
            Check(BitConverter.ToString(CoolerProtocol.Pack(25, 0x21, 0xA4, 6), 0, 8) ==
                  "02-5A-A5-21-04-A4-06-CF", "1700 转的校验字节");

            FakeHid f = new FakeHid();
            using (Cooler c = Ready(f))
            {
                Check(f.Sent.Count == 1 && f.Sent[0][3] == 0x45, "只读模式仅查询灯带");
                Check(c.ReadStatus() == null, "不重复使用旧状态");
                Check(!c.SetGear(0) && !c.SetGear(5) && !c.SetRpm(1299) && !c.SetRpm(4001)
                      && !c.SetColor(9, 8, 7, 101) && f.Sent.Count == 1, "非法输入不发指令");
                Check(c.ReleaseControl() && f.Sent.Count == 1, "未接管时不释放其他程序的控制");
                Check(c.SetRpm(2100) && c.SetRpm(2250) && f.Sent.Count == 4 && f.Sent[1][3] == 0x23 &&
                      f.Sent[2][3] == 0x21 && f.Sent[3][3] == 0x21, "连续设速只握手一次");
                Check(c.ReleaseControl() && c.ReleaseControl() && f.Sent.Count == 5 &&
                      f.Sent[4][3] == 0x24, "幂等退出");
                Check(c.SetGear(4) && f.Sent[5][3] == 8 && f.Sent[5][5] == 4 &&
                      c.ReadStatus().Gear == 4, "状态先于应答，且不改档位表");
                f.NoChange = true;
                Check(!c.SetGear(3), "未确认切换时不报成功");
                f.Deny = 0x21;
                Check(!c.SetRpm(2000) && f.Sent[f.Sent.Count - 1][3] == 0x24, "设速失败尝试释放");
                f.Offline = true;
                Check(c.ReadStatus() == null && !c.Connected && f.Disposed, "断线关闭句柄");
            }

            f = new FakeHid();
            using (Cooler c = Ready(f))
            {
                Check(c.SetLight(false) && f.Sent.Count == 1, "灯带状态未变不写入");
                Check(c.SetColor(0x25, 0x47, 0xF3, 68), "纯色上传");
                Check(f.Sent.Count == 23 && f.Sent[1][3] == 0x46 && f.Sent[2][3] == 0x41 &&
                      f.Sent[22][3] == 0x43, "按顺序开灯、初始化、提交");
                bool valid = true;
                for (int i = 0; i < 19; i++)
                {
                    byte[] block = f.Sent[3 + i];
                    valid &= block[3] == 0x47 && block[5] == i;
                    if (i % 3 == 0 && i < 18)
                        valid &= block[12] == 0x25 && block[13] == 0x47 && block[14] == 0xF3;
                }
                Check(valid && f.Sent[3][11] == 68, "六颗灯颜色和亮度完整，块编号严格 0..18");
                Check(c.SetColor(0x25, 0x47, 0xF3, 68) && f.Sent.Count == 23, "不重复提交相同颜色");
                f.FailBlock = 8;
                Check(!c.SetColor(9, 8, 7, 80) && f.Sent[f.Sent.Count - 1][3] == 0x47, "块失败时不提交");
            }
            Console.WriteLine("设备离线测试通过：{0} 项", passes);
        }

        private static void Listen()
        {
            using (ICoolerLink link = CoolerHid.Open())
            {
                Console.WriteLine("BS2 Pro：输入 {0}，输出 {1}", link.InputSize, link.OutputSize);
                byte[] bytes = new byte[link.InputSize];
                Stopwatch clock = Stopwatch.StartNew();
                int received = 0;
                while (clock.ElapsedMilliseconds < 3600 && received < 15)
                {
                    int used = link.Receive(bytes, 500);
                    if (used == 0) continue;
                    byte command;
                    byte[] payload;
                    received++;
                    if (CoolerProtocol.Unpack(bytes, used, out command, out payload))
                    {
                        if (command == 0xEF)
                        {
                            DeviceState state = CoolerProtocol.Decode(payload);
                            if (state != null)
                                Console.WriteLine("{0} ms  实际 {1}  目标 {2}  档位 {3}  实时 {4}  {5}  电源 {6}",
                                    clock.ElapsedMilliseconds, state.Rpm, state.TargetRpm, state.Gear, state.Smart, state.Supply, state.PowerOn);
                        }
                    }
                    else Console.WriteLine("未知帧头 {0}", BitConverter.ToString(bytes, 0, Math.Min(used, 5)));
                }
                Console.WriteLine("收到 {0} 份报告", received);
            }
        }
    }
}
