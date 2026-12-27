using System.Runtime.InteropServices;

namespace HDRPeakLock;

static unsafe class Dxgi
{
    [DllImport("dxgi")]
    static extern int CreateDXGIFactory1(in Guid guid, out nint factory);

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

    static nint* Table(nint obj) => *(nint**)obj;

    static nint Enumerate(nint obj, int slot, uint index)
    {
        nint result;
        int hr = ((delegate* unmanaged[Stdcall]<nint,uint,nint*,int>)Table(obj)[slot])(obj,index,&result);
        if (hr == unchecked((int)0x887A0002)) return 0; // DXGI_ERROR_NOT_FOUND
        Marshal.ThrowExceptionForHR(hr);
        return result;
    }

    public static (bool Hdr, float Peak) Read(string device)
    {
        // Recreate the factory for each sample to avoid stale output metadata.
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory));
        try
        {
            for (uint i = 0; ; i++)
            {
                var adapter = Enumerate(factory, 12, i); // EnumAdapters1
                if (adapter == 0) break;
                try
                {
                    for (uint j = 0; ; j++)
                    {
                        var output = Enumerate(adapter, 7, j); // EnumOutputs
                        if (output == 0) break;
                        try
                        {
                            var iid = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
                            if (Marshal.QueryInterface(output, in iid, out var output6) < 0) continue;
                            try
                            {
                                OutputDesc1 desc;
                                var getDesc1 = (delegate* unmanaged[Stdcall]<nint,OutputDesc1*,int>)Table(output6)[27];
                                Marshal.ThrowExceptionForHR(getDesc1(output6, &desc));
                                if (desc.Attached != 0 && new string(desc.Name) == device)
                                    return (desc.ColorSpace == 12, desc.Max);
                            }
                            finally { Marshal.Release(output6); }
                        }
                        finally { Marshal.Release(output); }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        throw new InvalidOperationException("找不到内屏对应的 DXGI 输出");
    }
}
