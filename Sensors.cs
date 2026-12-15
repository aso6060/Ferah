using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ferah;

public sealed record GpuState(string Name, double Use, int? Heat);
public sealed record DiskState(int Number, string Letters, double Use, double BytesPerSecond, int? Heat);
public sealed record ProcessState(string Name, double Cpu, long Memory, double Transfer);
public sealed record LiveState(double Cpu, int? CpuHeat, long MemoryUsed, long MemoryTotal, double Down, double Up,
    GpuState[] Gpus, DiskState[] Disks, ProcessState[] Processes);

public sealed class Sensors : IDisposable
{
    readonly IntPtr _query;
    readonly IntPtr _cpu, _zones, _engines, _idle, _transfer, _down, _up, _processCpu, _processMemory, _processTransfer;
    readonly List<Adapter> _adapters;

    public Sensors()
    {
        if (PdhOpenQuery(null, 0, out _query) != 0) throw new InvalidOperationException("Sayaçlar açılamadı");
        IntPtr Counter(string path) => PdhAddEnglishCounter(_query, path, 0, out var c) == 0 ? c : 0;
        _cpu = Counter(@"\Processor Information(_Total)\% Processor Time");
        _zones = Counter(@"\Thermal Zone Information(*)\High Precision Temperature");
        _engines = Counter(@"\GPU Engine(*)\Utilization Percentage");
        _idle = Counter(@"\PhysicalDisk(*)\% Idle Time");
        _transfer = Counter(@"\PhysicalDisk(*)\Disk Bytes/sec");
        _down = Counter(@"\Network Interface(*)\Bytes Received/sec");
        _up = Counter(@"\Network Interface(*)\Bytes Sent/sec");
        _processCpu = Counter(@"\Process(*)\% Processor Time");
        _processMemory = Counter(@"\Process(*)\Working Set - Private");
        _processTransfer = Counter(@"\Process(*)\IO Data Bytes/sec");
        _adapters = Adapters();
        PdhCollectQueryData(_query);
    }

    public LiveState Read()
    {
        PdhCollectQueryData(_query);
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref memory);

        var engines = Values(_engines).Select(v => (Name: v.Name[(v.Name.IndexOf("luid_", StringComparison.Ordinal) is >= 0 and var at ? at : 0)..], v.Value))
            .GroupBy(v => v.Name).Select(g => (Name: g.Key, Value: g.Sum(v => v.Value))).ToArray();
        var gpus = _adapters.Select(a =>
        {
            return (a.Integrated, State: new GpuState(a.Name,
                Math.Clamp(engines.Where(e => e.Name.StartsWith(a.Key, StringComparison.OrdinalIgnoreCase)).Select(e => e.Value).DefaultIfEmpty().Max(), 0, 100), GpuHeat(a.Handle)));
        }).ToArray();

        var transfer = Values(_transfer).ToDictionary(v => v.Name, v => v.Value);
        var disks = Values(_idle).Where(v => v.Name != "_Total").Select(v =>
        {
            var parts = v.Name.Split(' ', 2);
            return int.TryParse(parts[0], out var n)
                ? new DiskState(n, parts.Length > 1 ? parts[1] : "", Math.Clamp(100 - v.Value, 0, 100), transfer.GetValueOrDefault(v.Name), DiskHeat(n)) : null;
        }).OfType<DiskState>().Where(d => d.Letters.Length > 0).OrderBy(d => d.Letters).ToArray();

        var shared = gpus.Where(g => g.Integrated).Select(g => g.State.Heat).FirstOrDefault(h => h is not null);
        var zone = Values(_zones).Select(v => (int)Math.Round(v.Value / 10 - 273.15)).Where(Real).DefaultIfEmpty().Max();

        var memoryOf = Values(_processMemory).GroupBy(v => Plain(v.Name)).ToDictionary(g => g.Key, g => (long)g.Sum(v => v.Value));
        var transferOf = Values(_processTransfer).GroupBy(v => Plain(v.Name)).ToDictionary(g => g.Key, g => g.Sum(v => v.Value));
        var processes = Values(_processCpu).GroupBy(v => Plain(v.Name)).Where(g => g.Key is not ("_Total" or "Idle"))
            .Select(g => new ProcessState(g.Key, Math.Min(100, g.Sum(v => v.Value) / Environment.ProcessorCount), memoryOf.GetValueOrDefault(g.Key), transferOf.GetValueOrDefault(g.Key))).ToArray();

        var network = (Down: Values(_down), Up: Values(_up));
        return new(Math.Clamp(Value(_cpu), 0, 100), zone > 0 ? zone : shared,
            (long)(memory.Total - memory.Free), (long)memory.Total, network.Down.Select(v => v.Value).DefaultIfEmpty().Max(), network.Up.Select(v => v.Value).DefaultIfEmpty().Max(),
            [.. (gpus.Any(g => !g.Integrated) ? gpus.Where(g => !g.Integrated) : gpus).Select(g => g.State)], disks, processes);
    }

    static string Plain(string instance) => instance.LastIndexOf('#') is > 0 and var at ? instance[..at] : instance;

    static bool Real(int celsius) => celsius is > 30 and < 120;

    static double Value(IntPtr counter) => counter != 0 && PdhGetFormattedCounterValue(counter, 0x8200, 0, out var v) == 0 && v.Status <= 1 ? v.Value : 0;

    static List<(string Name, double Value)> Values(IntPtr counter)
    {
        var list = new List<(string, double)>();
        uint size = 0;
        if (counter == 0 || PdhGetFormattedCounterArray(counter, 0x8200, ref size, out _, 0) != 0x800007D2) return list;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, 0x8200, ref size, out var count, buffer) != 0) return list;
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + i * Marshal.SizeOf<CounterItem>());
                if (item.Value.Status <= 1) list.Add((Marshal.PtrToStringUni(item.Name)!, item.Value.Value));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)] struct CounterValue { public uint Status; public double Value; }
    [StructLayout(LayoutKind.Sequential)] struct CounterItem { public IntPtr Name; public CounterValue Value; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus { public uint Length, Load; public ulong Total, Free, A, B, C, D, E; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")] static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")] static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    sealed record Adapter(uint Handle, string Key, string Name, bool Integrated);

    static List<Adapter> Adapters()
    {
        var list = new List<Adapter>();
        try
        {
            var all = new AdapterInfo[32];
            var pin = GCHandle.Alloc(all, GCHandleType.Pinned);
            try
            {
                var request = new EnumAdapters { Count = 32, Items = pin.AddrOfPinnedObject() };
                if (D3DKMTEnumAdapters2(ref request) != 0) return list;
                foreach (var a in all.Take((int)request.Count))
                {
                    var flags = Query(a.Handle, 15, 4) is { } t ? BitConverter.ToUInt32(t) : 0;
                    var name = Query(a.Handle, 8, 2080) is { } r ? System.Text.Encoding.Unicode.GetString(r, 0, 520).Split('\0')[0] : "";
                    var memory = Query(a.Handle, 3, 24) is { } m ? BitConverter.ToInt64(m) : 0;
                    if ((flags & 1) == 0 || (flags & 4) != 0 || name.Length == 0 || list.Any(x => x.Name == name))
                    {
                        var handle = a.Handle;
                        D3DKMTCloseAdapter(ref handle);
                        continue;
                    }
                    list.Add(new(a.Handle, $"luid_0x{a.High:X8}_0x{a.Low:X8}", name, (flags & 32) != 0 || (flags & 16) == 0 && (memory < 1L << 30 || name == "AMD Radeon(TM) Graphics")));
                }
            }
            finally { pin.Free(); }
        }
        catch (EntryPointNotFoundException) { }
        return list;
    }

    static int? GpuHeat(uint adapter)
    {
        if (Query(adapter, 62, 64) is not { } p) return null;
        var heat = (int)Math.Round(BitConverter.ToUInt32(p, 56) / 10.0);
        return heat is > 0 and < 130 ? heat : null;
    }

    static byte[]? Query(uint adapter, int type, int size)
    {
        var data = new byte[size];
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var query = new AdapterQuery { Adapter = adapter, Type = type, Data = pin.AddrOfPinnedObject(), Size = (uint)size };
            return D3DKMTQueryAdapterInfo(ref query) == 0 ? data : null;
        }
        finally { pin.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)] struct AdapterInfo { public uint Handle, Low; public int High; public uint Sources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] struct EnumAdapters { public uint Count; public IntPtr Items; }
    [StructLayout(LayoutKind.Sequential)] struct AdapterQuery { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }
    [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumAdapters request);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint adapter);

    static int? DiskHeat(int number)
    {
        using var disk = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, 0, 3, 0, 0);
        if (disk.IsInvalid) return null;
        byte[] ask = new byte[12], answer = new byte[512];
        ask[0] = 52;
        if (!DeviceIoControl(disk, 0x2D1400, ask, ask.Length, answer, answer.Length, out var read, 0) || read < 28 || BitConverter.ToUInt16(answer, 12) == 0) return NvmeHeat(disk);
        int heat = BitConverter.ToInt16(answer, 26);
        return heat is > 0 and < 120 ? heat : null;
    }

    static int? NvmeHeat(SafeFileHandle disk)
    {
        if (NvmeLog(disk) is not { } log) return null;
        var heat = BitConverter.ToUInt16(log, 1) - 273;
        return heat is > 0 and < 120 ? heat : null;
    }

    public static (int Life, long Hours)? DiskLife(int number)
    {
        using var disk = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, 0, 3, 0, 0);
        return !disk.IsInvalid && NvmeLog(disk) is { } log && log[3] > 0 ? (Math.Max(0, 100 - log[5]), BitConverter.ToInt64(log, 128)) : null;
    }

    static byte[]? NvmeLog(SafeFileHandle disk)
    {
        var data = new byte[8 + 40 + 512];
        foreach (var (at, value) in new[] { (0, 50), (8, 3), (12, 2), (16, 2), (20, 0), (24, 40), (28, 512) }) BitConverter.TryWriteBytes(data.AsSpan(at), value);
        if (!DeviceIoControl(disk, 0x2D1400, data, data.Length, data, data.Length, out var read, 0) || read < data.Length) return null;
        return data[48..];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int read, IntPtr overlapped);

    public void Dispose()
    {
        PdhCloseQuery(_query);
        foreach (var a in _adapters) { var handle = a.Handle; D3DKMTCloseAdapter(ref handle); }
    }
}
