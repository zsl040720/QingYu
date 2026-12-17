using System;

namespace QingYu
{
    // 每个正在自动调速的设备各用一个实例。曲线或运行模式改变时调用 Reset。
    public sealed class FanCurve
    {
        public static readonly int[] Degrees = { 40, 55, 70, 80, 90 };
        private const int Minimum = 1300, Maximum = 4000;
        private int rpm, direction;
        private DateTime since, lastSample, lastStep;
        private int activeProfile = -1;

        // 飞智空间站 4.2.3.1，BS2 Pro 的 30 至 100 ℃ 原始点，间隔 10 ℃。
        // 本机原始表按供电和模式区分，CPU、GPU 共用同一组数值。见 docs/CurveSources.md。
        private static readonly int[][] Factory = {
            new[] { 1300, 1300, 1700, 2100, 2400, 2700, 2700, 2700 }, // 5 V 静音
            new[] { 1300, 1700, 2100, 2400, 2700, 2700, 2700, 2700 }, // 5 V 性能
            new[] { 1300, 1300, 1700, 2100, 2700, 3000, 3300, 3300 }, // 9 V 静音
            new[] { 1700, 1700, 2100, 2700, 3300, 3300, 3300, 3300 }, // 9 V 性能
            new[] { 1300, 1300, 1700, 2100, 2700, 3000, 3300, 3500 }, // 20 V 静音
            new[] { 1700, 1700, 2100, 2700, 3300, 3500, 4000, 4000 }  // 20 V 性能
        };

        private static int Supply(int maxRpm)
        {
            return maxRpm >= 4000 ? 2 : maxRpm >= 3300 ? 1 : 0;
        }

        private static int FactoryRpm(int[] row, int temperature)
        {
            if (temperature <= 30) return row[0];
            if (temperature >= 100) return row[7];
            int left = (temperature - 30) / 10;
            return row[left] + (row[left + 1] - row[left]) * (temperature % 10) / 10;
        }

        // 返回独立的显示表；数组下标为摄氏度，0..125。gpu 保留作传感器选择参数。
        public static int[] Profile(int index, int maxRpm, bool gpu)
        {
            int[] values = new int[126];
            if (index < 0 || index > 1 || (maxRpm > 0 && maxRpm < Minimum)) return values;
            int[] row = Factory[Supply(maxRpm) * 2 + index];
            for (int t = 0; t < values.Length; t++)
            {
                int speed = FactoryRpm(row, t);
                values[t] = maxRpm > 0 ? Math.Min(maxRpm, speed) : speed;
            }
            return values;
        }

        public int? Automatic(int index, int? cpu, int? gpu, int maxRpm, DateTime utcNow)
        {
            int c = Valid(cpu), g = Valid(gpu);
            if (index < 0 || index > 1 || (c == 0 && g == 0) || (maxRpm > 0 && maxRpm < Minimum))
            {
                Reset();
                return null;
            }
            int profile = Supply(maxRpm) * 2 + index;
            int[] row = Factory[profile];
            int target = Math.Max(c == 0 ? 0 : FactoryRpm(row, c), g == 0 ? 0 : FactoryRpm(row, g));
            int cap = maxRpm > 0 ? Math.Min(maxRpm, row[7]) : row[7];
            return Govern(Math.Min(target, cap), cap, true, profile, utcNow);
        }

        public static int[] Preset(int index)
        {
            switch (index)
            {
                case 0: return new[] { 1300, 1450, 1900, 2650, 4000 };
                case 2: return new[] { 1600, 2150, 2950, 3600, 4000 };
                default: return new[] { 1300, 1700, 2350, 3100, 4000 };
            }
        }

        private static int Bound(int value)
        {
            return Math.Max(Minimum, Math.Min(Maximum, value));
        }

        public static int Interpolate(int[] points, int temp)
        {
            if (points == null || points.Length != Degrees.Length) points = Preset(1);
            if (temp <= Degrees[0]) return Bound(points[0]);
            for (int i = 1; i < Degrees.Length; i++)
            {
                if (temp > Degrees[i]) continue;
                int a = Bound(points[i - 1]), b = Bound(points[i]);
                double t = (double)(temp - Degrees[i - 1]) / (Degrees[i] - Degrees[i - 1]);
                return (int)Math.Round(a + (b - a) * t, MidpointRounding.AwayFromZero);
            }
            return Bound(points[points.Length - 1]);
        }

        private static int Valid(int? temperature)
        {
            return temperature > 0 && temperature <= 125 ? temperature.Value : 0;
        }

        public int? Next(int[] points, int? cpu, int? gpu, int maxRpm, DateTime utcNow)
        {
            int temp = Math.Max(Valid(cpu), Valid(gpu));
            int cap = maxRpm > 0 ? Math.Min(maxRpm, Maximum) : 3000;
            if (temp == 0 || cap < Minimum)
            {
                Reset();
                return null;
            }

            return Govern(Math.Min(cap, Interpolate(points, temp)), cap, temp >= 80, -1, utcNow);
        }

        private int Govern(int target, int cap, bool immediateRise, int profile, DateTime utcNow)
        {
            // 休眠恢复或系统时间回拨后，旧样本已不能用来判断温度是否持续变化。
            if (rpm == 0 || profile != activeProfile || utcNow < lastSample || (utcNow - lastSample).TotalSeconds > 10)
            {
                Reset();
                activeProfile = profile;
                rpm = target;
            }
            lastSample = utcNow;
            rpm = Math.Min(rpm, cap); // 供电能力下降时，立即遵守新的转速上限。
            int trend = Math.Sign(target - rpm);
            if (trend != direction)
            {
                direction = trend;
                since = utcNow;
            }
            double held = (utcNow - since).TotalSeconds;
            if (trend > 0 && (immediateRise || held >= 1))
            {
                rpm = target;
                direction = 0;
            }
            else if (trend < 0 && held >= 4 && (utcNow - lastStep).TotalSeconds >= 1)
            {
                rpm = Math.Max(target, rpm - 150);
                lastStep = utcNow;
            }
            return rpm;
        }

        public void Reset()
        {
            rpm = direction = 0;
            lastStep = lastSample = since = DateTime.MinValue;
        }
    }
}
