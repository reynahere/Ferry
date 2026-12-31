using System;
using System.Runtime.InteropServices;

namespace Ferry
{
    // Query the physical radio without enumerating nearby networks or reading SSIDs.
    internal static class Radio
    {
        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint result, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);
        [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, uint op, IntPtr reserved, out uint size, out IntPtr data, IntPtr type);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WifiInterface {
            public Guid Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            public int State;
        }

        public static bool? IsOn()
        {
            IntPtr h = IntPtr.Zero, list = IntPtr.Zero;
            bool found = false;
            try {
                if (WlanOpenHandle(2, IntPtr.Zero, out uint _, out h) != 0 ||
                    WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return null;
                for (int i = 0; i < Marshal.ReadInt32(list); i++) {
                    var item = Marshal.PtrToStructure<WifiInterface>(list + 8 + i * Marshal.SizeOf<WifiInterface>());
                    if (WlanQueryInterface(h, ref item.Id, 4, IntPtr.Zero, out uint size, out IntPtr data, IntPtr.Zero) != 0) continue;
                    try {
                        for (int k = 0; k < Marshal.ReadInt32(data) && k * 12 + 16 <= size; k++) {
                            int sw = Marshal.ReadInt32(data, 8 + k * 12);
                            int hw = Marshal.ReadInt32(data, 12 + k * 12);
                            if (sw == 1 && hw == 1) return true;
                            if (sw == 2 || hw == 2) found = true;
                        }
                    } finally { WlanFreeMemory(data); }
                }
            } catch { return null; }
            finally {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
            }
            return found ? (bool?)false : null;
        }
    }
}
