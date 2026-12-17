using System;
using System.Runtime.InteropServices;
using System.Text;

namespace QingYu
{
    // 仅查即插即用节点，不打开任何输入设备。由外部监控线程每十秒调用一次 Read。
    public sealed class Peripherals : IDisposable
    {
        public bool KeyboardReceiver { get; private set; }
        public bool RazerSoundCard { get; private set; }
        public bool LogitechReceiver { get; private set; }
        public int? KeyboardBattery { get { return null; } }
        public string KeyboardName { get { return "VK87"; } }

        private const string Keyboard = @"HID\VID_05AC&PID_024F&MI_02&COL01\";
        private const string Razer = @"USB\VID_1532&PID_0529&MI_00\";
        private const string Logitech = @"USB\VID_046D&PID_C54D\";
        private const uint PresentEnumerator = 0x100 | 1, BufferSmall = 0x1A;
        private const uint Started = 8, HasProblem = 0x400;
        private static readonly Key BusName = new Key("540b947e-8b40-45bc-a8a2-6a0b894cbda2", 4);
        private static readonly Key HardwareIds = new Key("a45c254e-df1c-4efd-8020-67d146a850e0", 3);

        [StructLayout(LayoutKind.Sequential)]
        private struct Key
        {
            private readonly Guid format;
            private readonly uint id;
            public Key(string format, uint id) { this.format = new Guid(format); this.id = id; }
        }

        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint chars, string filter, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] byte[] buffer, uint chars, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_Parent(out uint parent, uint child, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_PropertyW(uint node, ref Key property, out uint type,
            [Out] byte[] data, ref uint size, uint flags);

        private static string[] Present(string bus)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint chars;
                if (CM_Get_Device_ID_List_SizeW(out chars, bus, PresentEnumerator) != 0 ||
                    chars < 2 || chars > 1024 * 1024) break;
                var data = new byte[chars * 2];
                uint result = CM_Get_Device_ID_ListW(bus, data, chars, PresentEnumerator);
                if (result == BufferSmall) continue; // 量长度和枚举之间设备可能刚插入。
                if (result == 0) return Encoding.Unicode.GetString(data).Split(new[] {'\0'}, StringSplitOptions.RemoveEmptyEntries);
                break;
            }
            return new string[0];
        }

        private static string Property(uint node, Key key)
        {
            uint type, size = 2048;
            var data = new byte[size];
            if (CM_Get_DevNode_PropertyW(node, ref key, out type, data, ref size, 0) != 0 ||
                (type != 0x12 && type != 0x2012) || size > data.Length) return "";
            return Encoding.Unicode.GetString(data, 0, (int)size).TrimEnd('\0');
        }

        private static bool StartedNode(string id, out uint node)
        {
            uint status, problem;
            return CM_Locate_DevNodeW(out node, id, 0) == 0 &&
                   CM_Get_DevNode_Status(out status, out problem, node, 0) == 0 &&
                   (status & (Started | HasProblem)) == Started;
        }

        internal static bool KeyboardMatch(string id, string product, string hardware)
        {
            // 此 VID/PID 也用于有线键盘和其他接收器；本机的厂商集合为 FFB5:0001。
            if (!id.StartsWith(Keyboard, StringComparison.OrdinalIgnoreCase) ||
                !product.Trim().Equals("2.4G Wireless Receiver", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string line in hardware.Split('\0'))
                if (line.Equals(@"HID_DEVICE_UP:FFB5_U:0001", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public void Read()
        {
            bool keyboard = false, sound = false, receiver = false;
            foreach (string id in Present("USB"))
            {
                uint node;
                if (id.StartsWith(Logitech, StringComparison.OrdinalIgnoreCase) && StartedNode(id, out node))
                    receiver = true;
                if (id.StartsWith(Razer, StringComparison.OrdinalIgnoreCase) && StartedNode(id, out node) &&
                    Property(node, BusName).Trim().Equals("Razer USB Sound Card", StringComparison.OrdinalIgnoreCase))
                    sound = true;
            }
            foreach (string id in Present("HID"))
            {
                uint node, parent;
                if (!id.StartsWith(Keyboard, StringComparison.OrdinalIgnoreCase) ||
                    !StartedNode(id, out node) || CM_Get_Parent(out parent, node, 0) != 0) continue;
                if (KeyboardMatch(id, Property(parent, BusName), Property(node, HardwareIds)))
                {
                    keyboard = true;
                    break;
                }
            }
            KeyboardReceiver = keyboard;
            LogitechReceiver = receiver;
            RazerSoundCard = sound;
        }

        // 只读配置管理器不分配持久句柄。
        public void Dispose() { }
    }
}
