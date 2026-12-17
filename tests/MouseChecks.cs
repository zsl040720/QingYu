using System;
using System.Diagnostics;

namespace QingYu
{
    internal static class MouseChecks
    {
        static int passed;
        static void Check(bool value, string what)
        {
            if (!value) throw new InvalidOperationException(what);
            passed++;
        }
        static void Main(string[] args)
        {
            const string sample = @"\\?\hid#vid_046d&pid_c54d&mi_02&col02#test";
            Check(MouseBattery.Match(sample), "识别电量端点");
            Check(!MouseBattery.Match(sample.Replace("mi_02", "mi_00")), "拒绝鼠标输入端点");
            Check(!MouseBattery.Match(sample.Replace("mi_02", "mi_01")), "拒绝键盘输入端点");
            Check(!MouseBattery.Match(sample.Replace("col02", "col01")), "拒绝短报告");
            Check(!MouseBattery.Match(sample.Replace("c54d", "c54d0")), "拒绝其他产品");
            var caps = new byte[20];
            var status = new byte[20];
            bool? charging;
            status[4] = 74;
            Check(MouseBattery.Decode(caps, status, out charging) == null, "不把分级当百分比");
            caps[5] = 3;
            status[6] = 1;
            Check(MouseBattery.Decode(caps, status, out charging) == 74 && charging == true, "充电中");
            status[4] = 100;
            status[6] = 3;
            Check(MouseBattery.Decode(caps, status, out charging) == 100 && charging == false, "满电");
            status[4] = 0;
            status[6] = 0;
            Check(MouseBattery.Decode(caps, status, out charging) == 0 && charging == false, "真实零电量");
            status[4] = 101;
            Check(MouseBattery.Decode(caps, status, out charging) == null && charging == null, "异常电量");
            Check(MouseBattery.Decode(caps, new byte[5], out charging) == null, "截断回包");
            Console.WriteLine("鼠标检查通过 {0} 项。", passed);
            if (Array.IndexOf(args, "--live") < 0) return;
            using (var mouse = new MouseBattery())
            {
                int runs = Array.IndexOf(args, "--repeat") < 0 ? 1 : 3;
                for (int i = 0; i < runs; i++)
                {
                    if (i != 0) System.Threading.Thread.Sleep(10000);
                    var timer = Stopwatch.StartNew();
                    int? value = mouse.Read();
                    Console.WriteLine("鼠标：{0}，电量：{1}%，在线：{2}，充电：{3}，耗时：{4} 毫秒。{5}",
                        mouse.Model, value, mouse.Online, mouse.Charging, timer.ElapsedMilliseconds, mouse.Reason);
                }
            }
        }
    }
}
