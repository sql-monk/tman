using System.Runtime.InteropServices;

namespace TMan.Native;

public sealed record DxgiAdapter(string Name, uint VendorId, uint DeviceId, ulong DedicatedVideoMemory,
    ulong DedicatedSystemMemory, ulong SharedSystemMemory, uint LuidLow, int LuidHigh, bool IsSoftware)
{
    /// <summary>Matches the "luid_0xHHHHHHHH_0xLLLLLLLL" part of GPU PDH instance names.</summary>
    public string LuidKey => $"luid_0x{LuidHigh:X8}_0x{LuidLow:X8}".ToLowerInvariant();
}

/// <summary>Enumerates GPUs via DXGI using raw vtable calls (no COM wrappers needed).</summary>
internal static unsafe class Dxgi
{
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    public static List<DxgiAdapter> EnumAdapters()
    {
        var list = new List<DxgiAdapter>();
        var iid = IID_IDXGIFactory1;
        if (NativeMethods.CreateDXGIFactory1(ref iid, out IntPtr factory) != 0 || factory == IntPtr.Zero)
            return list;
        try
        {
            var fvt = *(IntPtr**)factory;
            // IDXGIFactory1::EnumAdapters1 is vtable slot 12
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)fvt[12];
            byte* desc = stackalloc byte[320];
            for (uint i = 0; i < 16; i++)
            {
                IntPtr adapter;
                if (enumAdapters1(factory, i, &adapter) != 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var avt = *(IntPtr**)adapter;
                    // IDXGIAdapter1::GetDesc1 is vtable slot 10
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)avt[10];
                    if (getDesc1(adapter, desc) == 0)
                    {
                        string name = new string((char*)desc).Trim();
                        uint vendor = *(uint*)(desc + 256);
                        uint device = *(uint*)(desc + 260);
                        ulong dedVid = *(ulong*)(desc + 272);
                        ulong dedSys = *(ulong*)(desc + 280);
                        ulong shared = *(ulong*)(desc + 288);
                        uint luidLow = *(uint*)(desc + 296);
                        int luidHigh = *(int*)(desc + 300);
                        uint flags = *(uint*)(desc + 304);
                        list.Add(new DxgiAdapter(name, vendor, device, dedVid, dedSys, shared, luidLow, luidHigh, (flags & 2) != 0));
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        catch { /* DXGI unavailable */ }
        finally { Marshal.Release(factory); }
        return list;
    }
}
