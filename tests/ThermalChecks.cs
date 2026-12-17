using System;
using System.Diagnostics;
using System.Threading;

namespace QingYu
{
    internal static class ThermalChecks
    {
        private static int count;

        private static void Check(bool condition, string label)
        {
            if (!condition) throw new Exception("温度验证失败：" + label);
            count++;
        }

        private static void Main(string[] args)
        {
            Check(ThermalReader.DecodeCpu(0x1004f, 16) == 79, "华硕 CPU 温度查询样本");
            Check(!ThermalReader.DecodeCpu(79, 16).HasValue, "缺少传感器状态位");
            Check(!ThermalReader.DecodeCpu(0x1004f, 3).HasValue, "不完整响应");
            Check(!ThermalReader.DecodeCpu(0x10000, 16).HasValue, "传感器关闭");
            Check(!ThermalReader.DecodeCpu(0x1ffff, 16).HasValue, "传感器异常");
            Check(!ThermalReader.Celsius(0xffffffff).HasValue, "显卡异常码");
            Check(ThermalReader.Celsius(105) == 105, "保留有效高温值");
            var reader = new ThermalReader();
            using (reader)
            {
                var cpuOnly = reader.Read(false);
                Check(cpuOnly.Gpu == null && cpuOnly.GpuSource == "已关闭显卡监测", "关闭显卡监测");
                if (Array.IndexOf(args, "--live") >= 0)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (i != 0) Thread.Sleep(2000);
                        var timer = Stopwatch.StartNew();
                        var heat = reader.Read(true);
                        timer.Stop();
                        Console.WriteLine("CPU={0}°C ({1})，GPU={2}°C ({3})，耗时 {4} 毫秒",
                            heat.Cpu, heat.CpuSource, heat.Gpu, heat.GpuSource, timer.ElapsedMilliseconds);
                    }
                }
            }
            bool stopped = false;
            try { reader.Read(false); }
            catch (ObjectDisposedException) { stopped = true; }
            Check(stopped, "停止后不再采样");
            Console.WriteLine("温度检查通过 {0} 项。", count);
        }
    }
}
