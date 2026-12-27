using System.Runtime.InteropServices;

namespace HDRPeakLock;

// Direct IWbem calls keep the monitor brightness query independent of runtime COM marshalling.
static unsafe class Wmi
{
    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, int flags);
    [DllImport("ole32")] static extern void CoUninitialize();
    [DllImport("ole32")] static extern int CoCreateInstance(in Guid clsid, nint outer, int context, in Guid iid, out nint result);
    [DllImport("ole32")] static extern int CoSetProxyBlanket(nint proxy, int auth, int authz, nint principal, int level, int impersonation, nint identity, int capabilities);
    [DllImport("oleaut32")] static extern int VariantClear(void* value);

    static nint* Table(nint obj) => *(nint**)obj;

    public static int? Brightness()
    {
        int hr = CoInitializeEx(0, 0);
        if (hr < 0 && hr != unchecked((int)0x80010106)) return null;
        nint locator = 0, service = 0, rows = 0;
        nint ns = Marshal.StringToBSTR(@"ROOT\WMI");
        nint language = Marshal.StringToBSTR("WQL");
        nint query = Marshal.StringToBSTR("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
        try
        {
            if (CoCreateInstance(new Guid("4590f811-1d3a-11d0-891f-00aa004b2e24"), 0, 1,
                new Guid("dc12a687-737f-11cf-884d-00aa004b2e24"), out locator) < 0) return null;
            var connect = (delegate* unmanaged[Stdcall]<nint,nint,nint,nint,nint,int,nint,nint,nint*,int>)Table(locator)[3];
            if (connect(locator, ns, 0, 0, 0, 128, 0, 0, &service) < 0 ||
                CoSetProxyBlanket(service, 10, 0, 0, 3, 3, 0, 0) < 0) return null;
            var exec = (delegate* unmanaged[Stdcall]<nint,nint,nint,int,nint,nint*,int>)Table(service)[20];
            if (exec(service, language, query, 0x30, 0, &rows) < 0) return null;
            var next = (delegate* unmanaged[Stdcall]<nint,int,uint,nint*,uint*,int>)Table(rows)[4];
            int? result = null;
            long* value = stackalloc long[3]; // VARIANT on x64
            while (true)
            {
                nint row = 0;
                uint count = 0;
                int status = next(rows, 1500, 1, &row, &count);
                if (count == 0) return status == 1 ? result : null;
                try
                {
                    if (result != null) return null;
                    var get = (delegate* unmanaged[Stdcall]<nint,char*,int,void*,nint,nint,int>)Table(row)[4];
                    value[0] = 0;
                    fixed (char* name = "CurrentBrightness")
                        if (get(row, name, 0, value, 0, 0) < 0) return null;
                    if (*(ushort*)value == 17 && *(byte*)(value + 1) <= 100) result = *(byte*)(value + 1);
                    VariantClear(value);
                    if (result == null) return null;
                }
                finally { Marshal.Release(row); }
            }
        }
        finally
        {
            if (rows != 0) Marshal.Release(rows);
            if (service != 0) Marshal.Release(service);
            if (locator != 0) Marshal.Release(locator);
            Marshal.FreeBSTR(ns);
            Marshal.FreeBSTR(language);
            Marshal.FreeBSTR(query);
            if (hr >= 0) CoUninitialize();
        }
    }
}
