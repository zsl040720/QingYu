// 飞智 BS2 Pro 蓝牙 HID；协议参考 THRM，版权和 MIT 许可见 docs/DeviceSources.md。
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace QingYu
{
    public sealed class DeviceState
    {
        public int Rpm, TargetRpm, Gear, MaxRpm;
        public bool Smart, PowerOn;
        public bool? LightOn;
        public string Supply;
    }

    // 一台设备由一个后台工作线程串行调用。只读模式不取得调速权；只有
    // SetRpm 成功进入实时模式后，本实例才会在 ReleaseControl 时释放它。
    public sealed class Cooler : IDisposable
    {
        private readonly Func<ICoolerLink> openLink;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private ICoolerLink link;
        private byte[] input;
        private DeviceState latest;
        private bool pendingState, ownsRealtime, queriedLight;
        private bool? light;
        private int? savedColor;
        private long lastPulse, lastFlash = -1000;

        public bool Connected { get { return link != null; } }
        public string Error { get; private set; }

        public Cooler() : this(CoolerHid.Open) { }
        internal Cooler(Func<ICoolerLink> opener) { openLink = opener; }

        public bool Connect()
        {
            if (Connected) return true;
            try
            {
                link = openLink();
                input = new byte[link.InputSize];
                lastPulse = clock.ElapsedMilliseconds;
                Error = null;
                return true;
            }
            catch (Exception ex) { return Disconnect(ex); }
        }

        public void Dispose()
        {
            if (link != null) link.Dispose();
            link = null;
            latest = null;
            pendingState = ownsRealtime = queriedLight = false;
            light = null;
            savedColor = null;
        }

        private bool Fail(string reason)
        {
            Error = reason;
            return false;
        }

        private bool Disconnect(Exception ex)
        {
            Dispose();
            return Fail(ex.GetBaseException().Message);
        }

        // 状态通知可能早于命令应答。收到时只保存最后一条，不能把它当作应答或忽略。
        private bool Pump(int wait, out byte command, out byte[] payload)
        {
            command = 0;
            payload = null;
            int n = link.Receive(input, wait);
            if (n == 0) return false;
            if (!CoolerProtocol.Unpack(input, n, out command, out payload)) return true;
            if (command == 0xEF)
            {
                DeviceState state = CoolerProtocol.Decode(payload);
                if (state != null)
                {
                    latest = state;
                    pendingState = true;
                    lastPulse = clock.ElapsedMilliseconds;
                }
            }
            if (command == 0x45 && payload.Length > 0)
                light = payload[0] != 0;
            return true;
        }

        private bool Poll(int wait)
        {
            byte command;
            byte[] payload;
            return Pump(wait, out command, out payload);
        }

        // 取完 Windows 队列中积压的报告，避免使用早先命令的答复或过时转速。
        private void Drain()
        {
            for (int i = 0; i < 64 && Poll(2); i++) { }
        }

        private byte[] Request(byte cmd, int timeout, params byte[] parameters)
        {
            Drain();
            link.Send(CoolerProtocol.Pack(link.OutputSize, cmd, parameters));
            long end = clock.ElapsedMilliseconds + timeout;
            while (clock.ElapsedMilliseconds < end)
            {
                byte response;
                byte[] payload;
                if (!Pump(Math.Max(1, (int)(end - clock.ElapsedMilliseconds)), out response, out payload))
                    break;
                if (response == cmd && payload != null && payload.Length != 0) return payload;
            }
            return null;
        }

        private bool Ack(byte command, params byte[] parameters)
        {
            byte[] answer = Request(command, 900, parameters);
            if (answer == null) return Fail("设备未及时确认操作");
            byte code = answer[0];
            if (code == 1 || (command == 0x23 && code == 3) || (command == 0x24 && code == 2))
                return true;
            return Fail("设备未接受操作（状态 " + code + "）");
        }

        public DeviceState ReadStatus()
        {
            if (!Connected) return null;
            try
            {
                long stop = clock.ElapsedMilliseconds + (latest == null ? 750 : 220);
                while (!pendingState && clock.ElapsedMilliseconds < stop)
                {
                    if (!Poll(Math.Max(1, (int)(stop - clock.ElapsedMilliseconds)))) break;
                }
                if (!pendingState)
                {
                    if (clock.ElapsedMilliseconds - lastPulse >= 3500)
                    {
                        Dispose();
                        Fail("未收到 BS2 Pro 的状态，等待重连");
                    }
                    return null;
                }

                // 心跳不含灯带开关。每次连接只读一次，失败不影响转速和档位。
                if (!queriedLight)
                {
                    queriedLight = true;
                    Request(0x45, 350);
                }
                Drain();
                pendingState = false;
                latest.LightOn = light;
                Error = null;
                return latest;
            }
            catch (Exception ex) { Disconnect(ex); return null; }
        }

        private bool Ready()
        {
            Error = null;
            if (!Connected || latest == null || clock.ElapsedMilliseconds - lastPulse > 3000)
                return Fail("等待 BS2 Pro 上报最新状态");
            return true;
        }

        public bool SetGear(int gear)
        {
            if (gear < 1 || gear > 4) return Fail("档位应为 1 到 4");
            if (!Ready()) return false;
            try
            {
                if (!Ack(0x08, (byte)gear)) return false;
                long end = clock.ElapsedMilliseconds + 1350;
                while (clock.ElapsedMilliseconds < end)
                {
                    if (pendingState && !latest.Smart && latest.Gear == gear)
                    {
                        ownsRealtime = false;
                        return true;
                    }
                    if (!Poll(Math.Max(1, (int)(end - clock.ElapsedMilliseconds)))) break;
                }
                return Fail("设备未切换到指定档位，请检查供电");
            }
            catch (Exception ex) { return Disconnect(ex); }
        }

        public bool SetRpm(int rpm)
        {
            if (!Ready()) return false;
            int limit = latest.MaxRpm > 0 ? latest.MaxRpm : 4000;
            if (rpm < 1300 || rpm > limit) return Fail("转速应在 1300 到 " + limit + " 之间");
            try
            {
                if (!ownsRealtime)
                {
                    if (!Ack(0x23)) return false;
                    ownsRealtime = true;
                }
                if (Ack(0x21, (byte)(rpm & 255), (byte)(rpm >> 8))) return true;

                // 避免握手成功、设速失败后把设备留在无目标的实时模式。
                string reason = Error;
                ReleaseControl();
                return Fail(reason);
            }
            catch (Exception ex) { return Disconnect(ex); }
        }

        public bool ReleaseControl()
        {
            if (!ownsRealtime) return true;
            try
            {
                if (!Ack(0x24)) return false;
                ownsRealtime = false;
                Error = null;
                return true;
            }
            catch (Exception ex) { return Disconnect(ex); }
        }

        private bool SaveLight(byte command, byte value)
        {
            long wait = lastFlash + 150 - clock.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);
            try { return Ack(command, value); }
            finally { lastFlash = clock.ElapsedMilliseconds; }
        }

        public bool SetLight(bool enabled)
        {
            if (!Ready()) return false;
            try
            {
                if (light == enabled) return true;
                light = null;
                if (!SaveLight(0x46, enabled ? (byte)1 : (byte)0)) return false;
                light = enabled;
                return true;
            }
            catch (Exception ex) { return Disconnect(ex); }
        }

        public bool SetColor(byte red, byte green, byte blue, int brightness)
        {
            if (brightness < 0 || brightness > 100) return Fail("亮度应为 0 到 100");
            if (!SetLight(true)) return false;
            int key = (brightness << 24) | (red << 16) | (green << 8) | blue;
            if (savedColor == key) return true;
            savedColor = null;
            try
            {
                if (!Ack(0x41)) return false;
                // 六颗灯，每颗预留十个 RGB 关键帧；纯色只启用第一个。
                // 六字节头 + 180 字节灯效，按 10 字节分 19 帧，不发送其他索引。
                byte[] program = new byte[190];
                program[1] = 2;
                program[4] = 10;
                program[5] = (byte)brightness;
                for (int led = 0; led < 6; led++)
                {
                    int start = 6 + 30 * led;
                    program[start] = red;
                    program[start + 1] = green;
                    program[start + 2] = blue;
                }
                byte[] block = new byte[11];
                for (byte index = 0; index < 19; index++)
                {
                    block[0] = index;
                    Buffer.BlockCopy(program, index * 10, block, 1, 10);
                    if (!Ack(0x47, block)) return false;
                }
                if (!SaveLight(0x43, 1)) return false;
                savedColor = key;
                return true;
            }
            catch (Exception ex) { return Disconnect(ex); }
        }
    }

    internal interface ICoolerLink : IDisposable
    {
        int InputSize { get; }
        int OutputSize { get; }
        int Receive(byte[] buffer, int waitMs);
        void Send(byte[] report);
    }

    internal sealed class CoolerHid : ICoolerLink
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes
        {
            public int Size;
            public ushort Vendor, Product, Version;
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct Caps
        {
            public ushort Usage, Page, Input, Output;
        }

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out int size, ref Guid guid, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string id, [Out] char[] list, int size, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share,
            IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("hid.dll")]
        private static extern bool HidD_GetAttributes(SafeFileHandle file, ref Attributes data);
        [DllImport("hid.dll")]
        private static extern bool HidD_GetPreparsedData(SafeFileHandle file, out IntPtr data);
        [DllImport("hid.dll")]
        private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr data, out Caps caps);
        [DllImport("kernel32.dll")]
        private static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

        private readonly SafeFileHandle handle;
        private readonly FileStream io;
        private Task<int> pending;
        public int InputSize { get; private set; }
        public int OutputSize { get; private set; }

        internal static bool Matches(string path)
        {
            return path != null && path.StartsWith(
                @"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&0137d7_pid&1002_",
                StringComparison.OrdinalIgnoreCase);
        }

        internal static ICoolerLink Open()
        {
            Guid guid;
            HidD_GetHidGuid(out guid);
            int size;
            if (CM_Get_Device_Interface_List_SizeW(out size, ref guid, null, 0) != 0 || size < 1)
                throw new IOException("无法读取 Windows 蓝牙设备列表");
            char[] list = new char[size];
            if (CM_Get_Device_Interface_ListW(ref guid, null, list, size, 0) != 0)
                throw new IOException("设备列表已变化，请重试");
            string path = null;
            foreach (string p in new string(list).Split('\0'))
            {
                if (!Matches(p)) continue;
                if (path != null) throw new IOException("发现多台 BS2 Pro，请仅连接一台");
                path = p;
            }
            if (path == null) throw new IOException("未找到 BS2 Pro，请检查蓝牙配对和电源");
            return new CoolerHid(path);
        }

        private CoolerHid(string path)
        {
            // 可共享的重叠 I/O；不独占设备，也不扫描或打开其他型号。
            handle = CreateFile(path, 0xC0000000u, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                Attributes attr = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)) };
                if (!HidD_GetAttributes(handle, ref attr) || attr.Vendor != 0x37D7 || attr.Product != 0x1002)
                    throw new IOException("蓝牙接口与 BS2 Pro 不匹配");
                IntPtr data;
                if (!HidD_GetPreparsedData(handle, out data)) throw new IOException("无法读取 HID 描述");
                try
                {
                    Caps caps;
                    if (HidP_GetCaps(data, out caps) != 0x110000 || caps.Input < 13 || caps.Output < 17)
                        throw new IOException("BS2 Pro 报告长度不兼容");
                    InputSize = caps.Input;
                    OutputSize = caps.Output;
                }
                finally { HidD_FreePreparsedData(data); }
                io = new FileStream(handle, FileAccess.ReadWrite, 1, true);
            }
            catch { handle.Dispose(); throw; }
        }

        public int Receive(byte[] buffer, int waitMs)
        {
            // 超时保留唯一在途读取，下一轮仍用同一缓冲区接收，不阻塞也不丢帧。
            if (pending == null) pending = io.ReadAsync(buffer, 0, InputSize);
            if (!pending.Wait(waitMs)) return 0;
            int used = pending.Result;
            pending = null;
            if (used == 0) throw new IOException("BS2 Pro 已断开");
            return used;
        }

        public void Send(byte[] report)
        {
            Task write = io.WriteAsync(report, 0, OutputSize);
            if (!write.Wait(750))
            {
                ObserveFault(write);
                throw new IOException("蓝牙写入超时");
            }
        }

        private static void ObserveFault(Task task)
        {
            if (task != null) task.ContinueWith(t => { var ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        public void Dispose()
        {
            if (handle.IsClosed) return;
            CancelIoEx(handle, IntPtr.Zero);
            ObserveFault(pending);
            io.Dispose();
        }
    }

    internal static class CoolerProtocol
    {
        internal static byte[] Pack(int size, byte command, params byte[] payload)
        {
            if (payload.Length + 6 > size || payload.Length > 253) throw new ArgumentOutOfRangeException("size");
            byte[] data = new byte[size];
            data[0] = 2;
            data[1] = 0x5A;
            data[2] = 0xA5;
            data[3] = command;
            data[4] = (byte)(payload.Length + 2);
            Buffer.BlockCopy(payload, 0, data, 5, payload.Length);
            int sum = 0;
            for (int i = 3; i < payload.Length + 5; i++) sum += data[i];
            data[5 + payload.Length] = (byte)(sum & 255);
            return data;
        }

        internal static bool Unpack(byte[] data, int count, out byte cmd, out byte[] payload)
        {
            cmd = 0;
            payload = null;
            if (data == null || count < 6 || count > data.Length || data[0] != 1 ||
                data[1] != 0x5A || data[2] != 0xA5 || data[4] < 2 || data[4] + 4 > count)
                return false;
            int end = data[4] + 3;
            int sum = 0;
            for (int i = 3; i < end; i++) sum += data[i];
            if ((sum & 255) != data[end]) return false;
            cmd = data[3];
            payload = new byte[data[4] - 2];
            Buffer.BlockCopy(data, 5, payload, 0, payload.Length);
            return true;
        }

        internal static DeviceState Decode(byte[] p)
        {
            if (p == null || p.Length < 7) return null;
            int kind = (p[0] >> 4) & 15;
            return new DeviceState {
                PowerOn = (p[0] & 1) == 0,
                Gear = (p[0] & 8) != 0 ? 1 + ((p[0] >> 1) & 3) : 0,
                Smart = (p[1] & 1) != 0,
                Rpm = p[3] | (p[4] << 8), TargetRpm = p[5] | (p[6] << 8),
                MaxRpm = kind == 6 ? 4000 : kind == 4 ? 3300 : kind == 2 ? 2760 : 0,
                Supply = kind == 6 ? "超频供电" : kind == 4 ? "强劲供电" : kind == 2 ? "标准供电" : null
            };
        }
    }
}
