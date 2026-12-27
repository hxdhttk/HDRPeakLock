using System.Text.Json;
using System.Text.Json.Serialization;

namespace HDRPeakLock;

record Snapshot(string Panel, string Device, bool Hdr, int? Brightness, double Peak, double? EdidPeak, bool Partial, double WhiteNits, double RefreshHz, string Adapter);

[JsonSerializable(typeof(Snapshot))]
partial class StatusJson : JsonSerializerContext;

static class Program
{
    static int Main(string[] args)
    {
        try { return Run(args); }
        finally { Dxgi.Close(); }
    }

    static int Run(string[] args)
    {
        if (args is ["--status"])
        {
            try
            {
                var r = Panel.Read();
                var status = new Snapshot(r.Id.Split('-')[0], r.Device, r.Hdr, r.Brightness, r.Peak, r.EdidPeak, r.Partial, r.Nits, r.RefreshHz, r.Adapter);
                Console.WriteLine(JsonSerializer.Serialize(status, StatusJson.Default.Snapshot));
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
        bool watch = args is ["--watch"];
        if (!watch && args.Length != 0) return 2;
        using var gate = new Mutex(true, @"Local\HDRPeakLock", out bool first);
        if (!first) return 3;
        return Dashboard.Run(watch);
    }
}
