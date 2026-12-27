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

    public static int? Brightness() => Query(null, default);

    // A blocking, semisynchronous WMI subscription runs on its own COM thread.
    // Never pass the enumerator or the event object to the UI thread.
    public static void Watch(Action changed, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Query(changed, stop);
            if (stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30))) return;
        }
    }

    static int? Query(Action? changed, CancellationToken stop)
    {
        int hr = CoInitializeEx(0, 0);
        if (hr < 0 && hr != unchecked((int)0x80010106)) return null;
        nint locator = 0, service = 0, rows = 0;
        nint ns = Marshal.StringToBSTR(@"ROOT\WMI");
        nint language = Marshal.StringToBSTR("WQL");
        nint query = Marshal.StringToBSTR(changed == null
            ? "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE"
            : "SELECT * FROM WmiMonitorBrightnessEvent");
        try
        {
            if (CoCreateInstance(new Guid("4590f811-1d3a-11d0-891f-00aa004b2e24"), 0, 1,
                new Guid("dc12a687-737f-11cf-884d-00aa004b2e24"), out locator) < 0) return null;
            var connect = (delegate* unmanaged[Stdcall]<nint,nint,nint,nint,nint,int,nint,nint,nint*,int>)Table(locator)[3];
            if (connect(locator, ns, 0, 0, 0, 128, 0, 0, &service) < 0 ||
                CoSetProxyBlanket(service, 10, 0, 0, 3, 3, 0, 0) < 0) return null;
            // IWbemServices::ExecQuery or ExecNotificationQuery.
            var exec = (delegate* unmanaged[Stdcall]<nint,nint,nint,int,nint,nint*,int>)Table(service)[changed == null ? 20 : 22];
            if (exec(service, language, query, 0x30, 0, &rows) < 0) return null;
            var next = (delegate* unmanaged[Stdcall]<nint,int,uint,nint*,uint*,int>)Table(rows)[4];
            int? result = null;
            long* value = stackalloc long[3]; // VARIANT on x64
            while (true)
            {
                nint row = 0;
                uint count = 0;
                if (stop.IsCancellationRequested) return null;
                int status = next(rows, changed == null ? 1500 : 1000, 1, &row, &count);
                if (changed != null)
                {
                    if (row != 0) Marshal.Release(row);
                    if (status == 0x40004 && count == 0) continue; // WBEM_S_TIMEDOUT
                    if (status < 0 || count == 0 || stop.IsCancellationRequested) return null;
                    changed();
                    continue;
                }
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
