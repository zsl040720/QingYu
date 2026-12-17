using System;
using System.Diagnostics;
using QingYu;

internal static class PeripheralsChecks
{
    private static int passed;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("外设识别测试失败：" + name);
        passed++;
    }

    public static void Main(string[] args)
    {
        const string input = @"HID\VID_05AC&PID_024F&MI_02&COL01\TEST";
        const string product = "2.4G Wireless Receiver";
        const string usage = "HID_DEVICE_UP:FFB5_U:0001";
        Check(Peripherals.KeyboardMatch(input.ToLowerInvariant(), product, "OTHER\0" + usage + "\0HID_DEVICE"),
            "同一型号不同大小写和多值硬件 ID");
        Check(!Peripherals.KeyboardMatch(input, "Apple Keyboard", usage), "排除同 ID 有线键盘");
        Check(!Peripherals.KeyboardMatch(input, product, "HID_DEVICE_UP:FF60_U:0061"), "排除不同协议接收器");
        Check(!Peripherals.KeyboardMatch(input, product, usage + "0"), "不接受部分匹配");
        Check(!Peripherals.KeyboardMatch(input.Replace("COL01", "COL02"), product, usage), "不同集合不可替代");
        Check(!Peripherals.KeyboardMatch(input.Replace("05AC&PID_024F", "322E&PID_202C"), product, usage), "排除摄像头");
        Check(!Peripherals.KeyboardMatch(input, "", usage), "总线产品名缺失不猜测");
        using (var p = new Peripherals())
        {
            Check(!p.KeyboardBattery.HasValue, "不将电量未知当成零");
            Console.WriteLine("外设：{0} 项模拟及缺值检查通过。", passed);
            if (Array.IndexOf(args, "--live") < 0) return;
            var sw = Stopwatch.StartNew();
            p.Read();
            sw.Stop();
            Console.WriteLine("本机只读：{0} 接收器={1}，键盘电量={2}，雷蛇 USB 声卡={3}，罗技接收器={4}，首次扫描耗时={5:F1} 毫秒。",
                p.KeyboardName, p.KeyboardReceiver, p.KeyboardBattery.HasValue ? p.KeyboardBattery.ToString() : "未知",
                p.RazerSoundCard, p.LogitechReceiver, sw.Elapsed.TotalMilliseconds);
        }
    }
}
