using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace QingYu
{
    public sealed class Heat
    {
        public int? Cpu, Gpu;
        public string CpuSource, GpuSource;
    }

    // 由温度采样线程调用。两种温度独立获取，每次返回新样本，失败不沿用旧值。
    public sealed class ThermalReader : IDisposable
    {
        private bool disposed;
        private readonly object sync = new object();

        public Heat Read(bool includeGpu)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException("ThermalReader");
                var result = new Heat { CpuSource = "华硕 CPU 温度不可用", GpuSource = "已关闭显卡监测" };
                result.Cpu = ReadAsusCpu();
                if (result.Cpu.HasValue) result.CpuSource = "华硕 CPU 温度传感器";
                if (includeGpu) ReadGpu(result);
                return result;
            }
        }

        public void Dispose()
        {
            lock (sync) disposed = true;
        }

        // 华硕 ATKACPI 只读 DSTS 查询，固定 CPU 温度编号；不使用通用 ACPI 热区代替。
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
            IntPtr security, uint mode, uint attrs, IntPtr template);

        [DllImport("kernel32.dll")]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint op,
            [In] uint[] request, uint requestBytes, [Out] uint[] response, uint responseBytes,
            out uint received, IntPtr overlapped);

        private static int? ReadAsusCpu()
        {
            const uint ReadOnly = 0x80000000, OpenExisting = 3;
            using (var handle = CreateFile(@"\\.\ATKACPI", ReadOnly, 3, IntPtr.Zero,
                OpenExisting, 0x80, IntPtr.Zero))
            {
                if (handle.IsInvalid) return null;
                uint[] query = { 0x53545344, 8, 0x00120094, 0 };
                uint[] reply = new uint[4];
                uint bytes;
                if (!DeviceIoControl(handle, 0x0022240C, query, 16, reply, 16, out bytes, IntPtr.Zero))
                    return null;
                return DecodeCpu(reply[0], bytes);
            }
        }

        internal static int? DecodeCpu(uint status, uint bytes)
        {
            if (bytes < 4 || (status >> 16) != 1) return null;
            return Celsius(status & 0xffff);
        }

        internal static int? Celsius(uint value)
        {
            return value > 0 && value < 125 ? (int?)value : null;
        }

        // 先从 Windows 读取独显电源状态，休眠时不访问 NVML，避免轮询主动唤醒。
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { public Guid Format; public uint Id; }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] ids, uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key,
            out uint type, [Out] uint[] buffer, ref uint size, uint flags);

        private static int NvidiaPower()
        {
            const string Displays = "{4D36E968-E325-11CE-BFC1-08002BE10318}";
            const uint PresentDisplays = 0x200 | 0x100;
            uint length;
            if (CM_Get_Device_ID_List_SizeW(out length, Displays, PresentDisplays) != 0 ||
                length == 0 || length > 65536) return 0;
            var ids = new char[length];
            if (CM_Get_Device_ID_ListW(Displays, ids, length, PresentDisplays) != 0) return 0;
            foreach (string id in new string(ids).Split('\0'))
            {
                if (!id.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase)) continue;
                uint node, type, size = 64;
                if (CM_Locate_DevNodeW(out node, id, 0) != 0) continue;
                var key = new PropertyKey { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 32 };
                var data = new uint[16];
                if (CM_Get_DevNode_PropertyW(node, ref key, out type, data, ref size, 0) == 0 &&
                    size >= 8 && data[0] >= 8) return (int)data[1];
            }
            return 0;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlInit_v2();

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlShutdown();

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint value);

        private static void ReadGpu(Heat result)
        {
            result.GpuSource = "独显温度不可用";
            try
            {
                int power = NvidiaPower();
                if (power != 1)
                {
                    if (power >= 2 && power <= 4) result.GpuSource = "独显休眠中";
                    return;
                }
                if (nvmlInit_v2() != 0) return;
                try
                {
                    IntPtr gpu;
                    uint temp;
                    if (nvmlDeviceGetHandleByIndex_v2(0, out gpu) == 0 &&
                        nvmlDeviceGetTemperature(gpu, 0, out temp) == 0)
                    {
                        result.Gpu = Celsius(temp);
                        if (result.Gpu.HasValue) result.GpuSource = "NVIDIA NVML";
                    }
                }
                finally { nvmlShutdown(); }
            }
            catch (DllNotFoundException) { result.GpuSource = "未找到 NVIDIA 温度组件"; }
            catch (EntryPointNotFoundException) { result.GpuSource = "显卡温度接口不可用"; }
            catch (BadImageFormatException) { result.GpuSource = "显卡温度组件不兼容"; }
        }
    }
}
