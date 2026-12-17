using System;
using QingYu;

internal static class CurveChecks
{
    private static int count;
    private static void Check(bool passed, string description)
    {
        if (!passed) throw new Exception("温控测试失败：" + description);
        count++;
    }

    private static void VerifyProfile(int index, int cap, int[] expected)
    {
        int[] cpu = FanCurve.Profile(index, cap, false);
        int[] gpu = FanCurve.Profile(index, cap, true);
        string label = cap + (index == 0 ? " 静音" : " 性能");
        bool ok = cpu.Length == 126 && gpu.Length == 126;
        for (int i = 0; i < expected.Length; i++)
            ok &= cpu[30 + 10 * i] == expected[i] && gpu[30 + 10 * i] == expected[i];
        Check(ok, label + "：两路八个原厂点与公开配置相同");
        bool valid = cpu[0] == cpu[30] && cpu[125] == cpu[100];
        for (int t = 1; t < cpu.Length; t++)
            valid &= cpu[t] == gpu[t] && cpu[t] >= cpu[t - 1] && cpu[t] <= cap;
        Check(valid, label + "：端点钳位、单调性和限速");
    }

    private static void FactoryChecks()
    {
        // 从公开 intelligent_thermalv4.json 提取的 BS2Pro 对照值。
        VerifyProfile(0, 2760, new[] { 1300, 1300, 1700, 2100, 2400, 2700, 2700, 2700 });
        VerifyProfile(0, 3300, new[] { 1300, 1300, 1700, 2100, 2700, 3000, 3300, 3300 });
        VerifyProfile(0, 4000, new[] { 1300, 1300, 1700, 2100, 2700, 3000, 3300, 3500 });
        VerifyProfile(1, 2760, new[] { 1300, 1700, 2100, 2400, 2700, 2700, 2700, 2700 });
        VerifyProfile(1, 3300, new[] { 1700, 1700, 2100, 2700, 3300, 3300, 3300, 3300 });
        VerifyProfile(1, 4000, new[] { 1700, 1700, 2100, 2700, 3300, 3500, 4000, 4000 });
        var f = new FanCurve();
        DateTime t = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
        Check(f.Automatic(0, 65, 60, 4000, t) == 2400, "静音按八点线性插值");
        Check(f.Automatic(1, 65, 60, 4000, t) == 3000, "同温度切性能立即生效");
        Check(f.Automatic(1, 60, 85, 4000, t.AddSeconds(1)) == 3750, "显卡要求更高时立即拉升");
        Check(f.Automatic(1, 55, null, 4000, t.AddSeconds(2)) == 3750 &&
              f.Automatic(1, 55, null, 4000, t.AddSeconds(5)) == 3750 &&
              f.Automatic(1, 55, null, 4000, t.AddSeconds(6)) == 3600, "原厂模式保留降速迟滞");
        Check(f.Automatic(1, 90, 90, 3300, t.AddSeconds(7)) == 3300 &&
              f.Automatic(1, 90, 90, 2760, t.AddSeconds(8)) == 2700, "供电下降立即应用对应上限");
        Check(f.Automatic(0, 110, 90, 0, t.AddSeconds(9)) == 2700, "未知供电遵循原厂零号表");
        Check(f.Automatic(0, null, 95, 4000, t.AddSeconds(10)) == 3400, "只剩显卡时仍用真实温度");
        Check(f.Automatic(0, null, null, 4000, t.AddSeconds(11)) == null &&
              f.Automatic(0, 0, 255, 4000, t.AddSeconds(12)) == null, "没有可信温度时不产生控制目标");
        Check(f.Automatic(0, 45, 255, 4000, t.AddSeconds(13)) == 1500, "温度恢复后直接采用当前值");
        Check(f.Automatic(-1, 87, 65, 4000, t) == null && f.Automatic(0, 55, 45, 1100, t) == null,
              "模式未知或无可用转速区间时不下发");
        int[] display = FanCurve.Profile(1, 3300, true);
        display[60] = 0;
        Check(f.Automatic(1, 60, 60, 3300, t) == 2700, "修改显示表不污染实际控制");
    }

    public static void Main()
    {
        FactoryChecks();
        int[] p = FanCurve.Preset(1);
        int[] quiet = FanCurve.Preset(0);
        int[] fast = FanCurve.Preset(2);
        bool ordered = true;
        for (int t = 1; t <= 125; t++)
        {
            int a = FanCurve.Interpolate(quiet, t);
            int b = FanCurve.Interpolate(p, t);
            int c = FanCurve.Interpolate(fast, t);
            ordered &= 1300 <= a && a <= b && b <= c && c <= 4000;
            foreach (int[] curve in new[] { quiet, p, fast })
                ordered &= FanCurve.Interpolate(curve, t - 1) <= FanCurve.Interpolate(curve, t);
        }
        Check(ordered, "预设在整个区间内按强度排序、单调且不越界");
        quiet[1] = 4000;
        Check(FanCurve.Preset(0)[1] < p[1], "编辑预设不污染下次创建的曲线");
        int[] line = { 1300, 1600, 1900, 2300, 4000 };
        Check(FanCurve.Interpolate(line, -1) == 1300 && FanCurve.Interpolate(line, 130) == 4000, "温度越界取端点");
        Check(FanCurve.Interpolate(line, 70) == 1900 && FanCurve.Interpolate(line, 75) == 2100, "端点与线性插值");
        Check(FanCurve.Interpolate(null, 55) == p[1] && FanCurve.Interpolate(new int[0], 80) == p[3], "损坏的配置回到均衡曲线");
        Check(FanCurve.Interpolate(new[] { int.MinValue, int.MaxValue, 0, 0, 0 }, 45) == 2200, "异常转速先限幅再插值");

        var f = new FanCurve();
        DateTime start = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
        Func<double, int?, int?, int?> step = (s, cpu, gpu) => f.Next(line, cpu, gpu, 4000, start.AddSeconds(s));
        Check(step(0, 50, 70) == 1900, "采用较热的显卡温度");
        Check(step(1, 75, 70) == 1900 && step(2, 70, 60) == 1900, "短暂温度尖峰不提速");
        Check(step(3, 75, null) == 1900 && step(4, 75, null) == 2100, "持续升温正常响应");
        Check(step(5, 90, 40) == 4000, "处理器高温立即响应");
        Check(step(6, 40, null) == 4000 && step(9, 40, null) == 4000, "降速前等待");
        Check(step(10, 40, null) == 3850 && step(10.5, 40, null) == 3850 && step(11, 40, null) == 3700, "每秒降速不超过 150 转");
        Check(step(12, 40, 90) == 4000, "降速时遇到高温立即恢复");
        Check(step(13, null, null) == null && step(14, 0, 255) == null, "双路无效不返回伪造转速");
        Check(step(15, -1, 55) == 1600 && step(16, 80, 255) == 2300, "恢复时只使用有效的一路");
        Check(f.Next(line, 95, null, 0, start.AddSeconds(17)) == 3000, "未知供电上限");
        Check(f.Next(line, 95, null, 2800, start.AddSeconds(18)) == 2800, "供电切换立即限速");
        Check(f.Next(line, 95, null, 5000, start.AddSeconds(19)) == 4000, "不超过机型上限");
        Check(f.Next(line, 95, null, 1200, start.AddSeconds(20)) == null, "无可用转速区间时不下发");
        step(21, 90, 90);
        Check(step(40, 40, null) == 1300, "休眠恢复忽略旧状态");
        step(41, 90, 90);
        step(42, 40, 40);
        step(46, 40, 40);
        Check(step(0, 90, 90) == 4000 && step(1, 40, null) == 4000 && step(5, 40, null) == 3850, "时钟回拨后仍能正常降速");
        f.Reset();
        Check(step(6, 40, null) == 1300, "切换曲线可立即生效");
        Console.WriteLine("自动温控：{0} 项模拟测试通过", count);
    }
}
