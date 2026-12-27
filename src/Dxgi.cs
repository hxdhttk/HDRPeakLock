using System.Runtime.InteropServices;

namespace HDRPeakLock;

static unsafe class Dxgi
{
    [DllImport("dxgi")]
    static extern int CreateDXGIFactory1(in Guid guid, out nint factory);

    [StructLayout(LayoutKind.Sequential)]
    struct AdapterDesc
    {
        public fixed char Name[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint VideoMemory, SystemMemory, SharedMemory;
        public Panel.Luid Luid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct OutputDesc1
    {
        public fixed char Name[32];
        public fixed int Bounds[4];
        public int Attached, Rotation;
        public nint Monitor;
        public int Bits, ColorSpace;
        public fixed float Chromaticity[8];
        public float Min, Max, FullFrame;
    }

    // Shared by sampling and verification workers. No DXGI calls on window messages.
    static readonly object gate = new();
    static nint factory, output6;
    static Panel.Luid boundLuid;
    static string? boundId, boundDevice;
    static string adapterName = "";
    static int invalidated;
    static nint* Table(nint obj) => *(nint**)obj;

    public static void Invalidate() => Interlocked.Exchange(ref invalidated, 1);

    static void Clear()
    {
        if (output6 != 0) Marshal.Release(output6);
        if (factory != 0) Marshal.Release(factory);
        output6 = factory = 0;
        boundId = boundDevice = null;
    }

    public static void Close()
    {
        lock (gate) Clear();
    }

    static bool IsCurrent() =>
        ((delegate* unmanaged[Stdcall]<nint,int>)Table(factory)[13])(factory) != 0;

    static bool Describe(nint output, string device, out OutputDesc1 desc)
    {
        var get = (delegate* unmanaged[Stdcall]<nint,OutputDesc1*,int>)Table(output)[27];
        OutputDesc1 value = default;
        int hr = get(output, &value);
        desc = value;
        return hr >= 0 && value.Attached != 0 && new string(value.Name) == device;
    }

    static OutputDesc1 Bind(Panel.Luid luid, string device)
    {
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(new Guid("1bc6ea02-ef36-464f-bf0c-21ca39e5168a"), out factory));
        var byLuid = (delegate* unmanaged[Stdcall]<nint,Panel.Luid,Guid*,nint*,int>)Table(factory)[26];
        var iid = new Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"); // IDXGIAdapter
        nint adapter = 0;
        Marshal.ThrowExceptionForHR(byLuid(factory, luid, &iid, &adapter));
        try
        {
            AdapterDesc info;
            var getDesc = (delegate* unmanaged[Stdcall]<nint,AdapterDesc*,int>)Table(adapter)[8];
            Marshal.ThrowExceptionForHR(getDesc(adapter, &info));
            if (info.Luid != luid) throw new InvalidOperationException("内屏适配器标识不一致");
            adapterName = new string(info.Name);

            var enumerate = (delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Table(adapter)[7];
            var iid6 = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
            for (uint j = 0; ; j++)
            {
                nint output;
                int hr = enumerate(adapter, j, &output);
                if (hr == unchecked((int)0x887A0002)) break;
                Marshal.ThrowExceptionForHR(hr);
                try
                {
                    if (Marshal.QueryInterface(output, in iid6, out var candidate) < 0) continue;
                    try
                    {
                        if (!Describe(candidate, device, out var desc)) continue;
                        output6 = candidate;
                        candidate = 0;
                        return desc;
                    }
                    finally { if (candidate != 0) Marshal.Release(candidate); }
                }
                finally { Marshal.Release(output); }
            }
        }
        finally { Marshal.Release(adapter); }
        throw new InvalidOperationException("内屏所属适配器上找不到匹配的 DXGI 输出");
    }

    public static (bool Hdr, float Peak, string Adapter) Read(Panel.Luid luid, string id, string device)
    {
        lock (gate)
        {
            try
            {
                OutputDesc1 desc;
                if (Interlocked.Exchange(ref invalidated, 0) != 0 || output6 == 0 ||
                    boundLuid != luid || boundId != id || boundDevice != device || !IsCurrent() ||
                    !Describe(output6, device, out desc))
                {
                    Clear();
                    desc = Bind(luid, device);
                    boundLuid = luid;
                    boundId = id;
                    boundDevice = device;
                }
                return (desc.ColorSpace == 12, desc.Max, adapterName);
            }
            catch { Clear(); throw; }
        }
    }
}
