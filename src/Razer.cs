using System;
using System.Runtime.InteropServices;

namespace QingYu
{
    // 仅读取雷蛇 USB 声卡的 Windows 播放端点控制值。未接声卡时不回退到系统默认音箱。
    public static class RazerAudio
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { public Guid Format; public uint Id; }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] ids, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type,
            out Guid value, ref uint size, uint flags);

        private static Guid Container(string instance)
        {
            uint node, type, size = 16;
            Guid value;
            var key = new PropertyKey { Format = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), Id = 2 };
            if (CM_Locate_DevNodeW(out node, instance, 0) != 0 ||
                CM_Get_DevNode_PropertyW(node, ref key, out type, out value, ref size, 0) != 0 ||
                type != 13 || size != 16) return Guid.Empty;
            return value;
        }

        private static Guid FindCard()
        {
            const uint PresentUsb = 0x101; // PRESENT | FILTER_ENUMERATOR
            uint count;
            if (CM_Get_Device_ID_List_SizeW(out count, "USB", PresentUsb) != 0 ||
                count < 2 || count > 1024 * 1024) return Guid.Empty;
            char[] ids = new char[count];
            if (CM_Get_Device_ID_ListW("USB", ids, count, PresentUsb) != 0) return Guid.Empty;
            foreach (string id in new string(ids).Split('\0'))
            {
                if (id.StartsWith(@"USB\VID_1532&PID_0529\", StringComparison.OrdinalIgnoreCase))
                    return Container(id);
            }
            return Guid.Empty;
        }

        // 按 Windows SDK mmdeviceapi.h / endpointvolume.h 的 IUnknown 接口顺序声明。
        // 保留槽只用于定位只读方法，不调用播放、录音、调音或切换输出设备的接口。
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class Enumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            void EnumAudioEndpoints(int flow, uint mask, out IDevicesList list);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevicesList
        {
            void GetCount(out uint count);
            void Item(uint index, out IEndpoint endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEndpoint
        {
            void Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            void Reserved1();
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVolume
        {
            void Reserved0();
            void Reserved1();
            void Reserved2();
            void Reserved3();
            void Reserved4();
            void Reserved5();
            void GetMasterVolumeLevelScalar(out float scalar);
            void Reserved7();
            void Reserved8();
            void Reserved9();
            void Reserved10();
            void Reserved11();
            void GetMute(out int value);
        }

        private static void Release(object rcw)
        {
            if (rcw != null) Marshal.ReleaseComObject(rcw);
        }

        public static int? Read(out bool muted)
        {
            muted = false;
            Guid card = FindCard();
            if (card == Guid.Empty) return null;
            IDevices devices = null;
            IDevicesList outputs = null;
            try
            {
                devices = (IDevices)new Enumerator();
                devices.EnumAudioEndpoints(0, 1, out outputs); // eRender, DEVICE_STATE_ACTIVE
                uint count;
                outputs.GetCount(out count);
                for (uint i = 0; i < count; i++)
                {
                    IEndpoint endpoint = null;
                    object volumeObject = null;
                    try
                    {
                        outputs.Item(i, out endpoint);
                        string id;
                        endpoint.GetId(out id);
                        if (Container(@"SWD\MMDEVAPI\" + id) != card) continue;
                        Guid iid = typeof(IVolume).GUID;
                        endpoint.Activate(ref iid, 23, IntPtr.Zero, out volumeObject);
                        var volume = (IVolume)volumeObject;
                        float scalar;
                        int silent;
                        volume.GetMasterVolumeLevelScalar(out scalar);
                        volume.GetMute(out silent);
                        if (!(scalar >= 0 && scalar <= 1)) return null;
                        muted = silent != 0;
                        return (int)Math.Round(scalar * 100, MidpointRounding.AwayFromZero);
                    }
                    catch (COMException) { /* 枚举期间拔插：继续检查其他播放端点。 */ }
                    finally { Release(volumeObject); Release(endpoint); }
                }
            }
            catch (COMException) { }
            catch (InvalidCastException) { }
            finally { Release(outputs); Release(devices); }
            return null;
        }
    }
}
