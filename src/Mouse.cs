using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace QingYu
{
    // 仅访问 LIGHTSPEED 接收器的 HID++ 长报告管理集合，不打开鼠标、键盘输入集合。
    public sealed class MouseBattery : IDisposable
    {
        public string Model { get; private set; }
        public bool? Charging { get; private set; }
        public bool? Online { get; private set; }
        internal string Reason { get; private set; }
        private int sequence, age;
        private bool disposed;

        public int? Read()
        {
            if (disposed) return null;
            // 首个功能查询偶尔无应答。关闭本次管理句柄，换软件编号重试一次；
            // 若仍无结果，返回未知而不是上一次电量或 0%。
            try { return Sample(); }
            catch (TimeoutException)
            {
                try { return Sample(); }
                catch (TimeoutException) { Reason = "接收器未及时响应"; return null; }
            }
        }

        private int? Sample()
        {
            Online = null;
            Charging = null;
            Reason = null;
            try
            {
                string path = ReceiverPath();
                if (path == null) { Online = false; return null; }
                using (var handle = CreateFile(path, 0xc0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero))
                {
                    if (handle.IsInvalid || !ManagementPort(handle))
                    {
                        Reason = "接收器管理接口不可用";
                        return null;
                    }
                    using (var stream = new FileStream(handle, FileAccess.ReadWrite, 1, true))
                    {
                        var timer = Stopwatch.StartNew();
                        byte[] index = Query(stream, timer, 0, 0, 0x10, 0x04);
                        if (index == null) { Online = false; return null; }
                        Online = true;
                        int? level = null;
                        if (Supported(index))
                        {
                            var caps = Query(stream, timer, index[4], 0);
                            if (caps != null && (caps[5] & 2) != 0)
                            {
                                var info = Query(stream, timer, index[4], 1);
                                bool? charging;
                                level = Decode(caps, info, out charging);
                                Charging = charging;
                            }
                            else Reason = "未报告百分比能力";
                        }
                        else Reason = "鼠标未提供统一电量功能";
                        if (Model == null || age++ >= 6)
                        {
                            age = 0;
                            try { Model = Name(stream, timer); }
                            catch (Exception) { Model = null; }
                        }
                        return level;
                    }
                }
            }
            catch (TimeoutException)
            {
                if (!Online.HasValue) throw;
                Reason = "鼠标电量查询超时";
                return null;
            }
            catch (Exception) { Reason = "未读到鼠标电量"; return null; }
            finally
            {
                if (Online != true) { Model = null; age = 0; }
            }
        }

        public void Dispose() { disposed = true; }

        internal static int? Decode(byte[] caps, byte[] info, out bool? charging)
        {
            charging = null;
            if (caps == null || info == null || caps.Length < 6 || info.Length < 7 ||
                (caps[5] & 2) == 0 || info[4] > 100) return null;
            switch (info[6])
            {
                case 0: case 3: charging = false; break;
                case 1: case 2: case 4: charging = true; break;
            }
            return info[4];
        }

        private static bool Supported(byte[] index)
        {
            return index != null && index[4] != 0 && index[4] < 0xff;
        }

        private string Name(FileStream io, Stopwatch timer)
        {
            var index = Query(io, timer, 0, 0, 0, 5);
            if (!Supported(index)) return null;
            var count = Query(io, timer, index[4], 0);
            if (count == null || count[4] == 0 || count[4] > 64) return null;
            var name = new byte[count[4]];
            for (int pos = 0; pos < name.Length; pos += 16)
            {
                var part = Query(io, timer, index[4], 1, (byte)pos);
                if (part == null) return null;
                Buffer.BlockCopy(part, 4, name, pos, Math.Min(16, name.Length - pos));
            }
            string model = new UTF8Encoding(false, true).GetString(name).Trim('\0', ' ');
            foreach (char c in model) if (char.IsControl(c)) return null;
            return model.Length > 0 ? model : null;
        }

        private static void Wait(FileStream io, Stopwatch timer, long deadline, Task task)
        {
            if (task.Wait(Math.Max(0, (int)(deadline - timer.ElapsedMilliseconds)))) return;
            task.ContinueWith(t => { var ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            CancelIoEx(io.SafeFileHandle, IntPtr.Zero);
            throw new TimeoutException();
        }

        // 只发功能索引、统一电量能力/状态、设备名称长度/分段等公开查询。
        private byte[] Query(FileStream io, Stopwatch timer, byte feature, byte function, params byte[] args)
        {
            long end = Math.Min(1150, timer.ElapsedMilliseconds + 250);
            if (timer.ElapsedMilliseconds >= end) throw new TimeoutException();
            var request = new byte[20];
            request[0] = 0x11;
            request[1] = 1; // C54D 主鼠标槽
            request[2] = feature;
            request[3] = (byte)((function << 4) | (3 + (sequence++ & 3)));
            args.CopyTo(request, 4);
            Wait(io, timer, end, io.WriteAsync(request, 0, 20));
            var reply = new byte[20];
            while (timer.ElapsedMilliseconds < end)
            {
                var read = io.ReadAsync(reply, 0, 20);
                Wait(io, timer, end, read);
                if (read.Result != 20) return null;
                if (reply[0] != 0x11 || reply[1] != 1) continue;
                if (reply[2] == 0xff && reply[3] == feature && reply[4] == request[3]) return null;
                if (reply[2] == feature && reply[3] == request[3]) return reply;
            }
            return null;
        }

        internal static bool Match(string path)
        {
            const string port = @"\\?\HID#VID_046D&PID_C54D&MI_02&COL02#";
            return path != null && path.StartsWith(port, StringComparison.OrdinalIgnoreCase);
        }

        private static string ReceiverPath()
        {
            Guid hid;
            HidD_GetHidGuid(out hid);
            int size;
            if (CM_Get_Device_Interface_List_SizeW(out size, ref hid, null, 0) != 0 ||
                size < 2 || size > 1024 * 1024) return null;
            var paths = new char[size];
            if (CM_Get_Device_Interface_ListW(ref hid, null, paths, size, 0) != 0) return null;
            string found = null;
            foreach (string path in new string(paths).Split('\0'))
            {
                if (!Match(path)) continue;
                if (found != null) return null;
                found = path;
            }
            return found;
        }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct Caps { public ushort Usage, UsagePage, Input, Output; }

        private static bool ManagementPort(SafeFileHandle handle)
        {
            IntPtr raw;
            if (!HidD_GetPreparsedData(handle, out raw)) return false;
            try
            {
                Caps c;
                return HidP_GetCaps(raw, out c) == 0x110000 && c.UsagePage == 0xff00 &&
                       c.Usage == 2 && c.Input == 20 && c.Output == 20;
            }
            finally { HidD_FreePreparsedData(raw); }
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid hid);
        [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr raw);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr raw, out Caps c);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out int n, ref Guid type, string id, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid type, string id, [Out] char[] data, int n, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sa,
            uint disposition, uint attributes, IntPtr template);
        [DllImport("kernel32.dll")] private static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
    }
}
