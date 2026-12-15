using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ferah;

public sealed record Fact(string Name, string Value);
public sealed record Part(string Title, string Model, List<Fact> Facts, string? Note = null);

public static class Hardware
{
    public static List<Part> Read()
    {
        var list = new List<Part>();
        foreach (var read in new Func<IEnumerable<Part>>[] { Computer, Processor, Graphics, Memory, Disks, Screens, Network, Sound, Battery })
            try { list.AddRange(read().Select(p => p with { Facts = [.. p.Facts.Where(f => !string.IsNullOrWhiteSpace(f.Value))] })); }
            catch (Exception) { }
        return list;
    }

    static List<Dictionary<string, object?>> Ask(string from, string fields, string space = @"root\cimv2")
    {
        dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
        var list = new List<Dictionary<string, object?>>();
        foreach (var item in locator.ConnectServer(".", space).ExecQuery($"SELECT {fields} FROM {from}"))
        {
            var row = new Dictionary<string, object?>();
            foreach (var f in fields.Split(',')) row[f] = item.Properties_.Item(f).Value;
            list.Add(row);
        }
        return list;
    }

    static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    static string S(this Dictionary<string, object?> row, string field) => string.Join(' ', (Convert.ToString(row[field], CultureInfo.InvariantCulture) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    static long N(this Dictionary<string, object?> row, string field) => row[field] is char c ? c : long.TryParse(row.S(field), out var n) ? n : 0;
    static string Day(string wmi) => DateTime.TryParseExact(wmi.Length >= 8 ? wmi[..8] : "", "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("d MMMM yyyy", Turkish) : "";
    static string Gb(long bytes) => $"{Math.Round(bytes / (double)(1L << 30)):0} GB";
    static string DiskSize(long bytes) => bytes >= 950_000_000_000 ? $"{(bytes / 1e12).ToString("0.#", Turkish)} TB" : $"{bytes / 1e9:0} GB";
    static string Join(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));

    static string Real(string s) => s.Contains("O.E.M", StringComparison.OrdinalIgnoreCase) || s.StartsWith("System ", StringComparison.OrdinalIgnoreCase) || s is "Default string" or "Unknown" or "None" ? "" : s;

    static IEnumerable<Part> Computer()
    {
        var pc = Ask("Win32_ComputerSystem", "Manufacturer,Model,SystemFamily")[0];
        var board = Ask("Win32_BaseBoard", "Manufacturer,Product")[0];
        var bios = Ask("Win32_BIOS", "SMBIOSBIOSVersion,ReleaseDate")[0];
        var os = Ask("Win32_OperatingSystem", "Caption,InstallDate")[0];
        var version = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", null) as string ?? "";
        var secure = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled", null);
        var name = $"{Real(pc.S("Manufacturer"))} {(Real(pc.S("SystemFamily")) is { Length: > 3 } family ? family : Real(pc.S("Model")))}".Trim();
        yield return new("Bilgisayar", name.Length > 0 ? name : "Toplama bilgisayar",
        [
            new("Model kodu", Real(pc.S("Model"))),
            new("Anakart", $"{Real(board.S("Manufacturer"))} {Real(board.S("Product"))}".Trim()),
            new("BIOS", Join(bios.S("SMBIOSBIOSVersion"), Day(bios.S("ReleaseDate")))),
            new("Windows", $"{os.S("Caption").Replace("Microsoft ", "")} {version}".Trim()),
            new("Windows kurulumu", Day(os.S("InstallDate"))),
            new("Güvenli önyükleme", secure switch { 1 => "Açık", 0 => "Kapalı", _ => "" })
        ]);
    }

    static IEnumerable<Part> Processor()
    {
        var hypervisor = Ask("Win32_ComputerSystem", "HypervisorPresent")[0].S("HypervisorPresent") == "True";
        foreach (var c in Ask("Win32_Processor", "Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed,L2CacheSize,L3CacheSize,SocketDesignation,VirtualizationFirmwareEnabled"))
            yield return new("İşlemci", c.S("Name"),
            [
                new("Çekirdek", $"{c.N("NumberOfCores")} çekirdek, {c.N("NumberOfLogicalProcessors")} iş parçacığı"),
                new("Temel hız", $"{(c.N("MaxClockSpeed") / 1000.0).ToString("0.0", Turkish)} GHz"),
                new("Önbellek", Join(c.N("L2CacheSize") is > 0 and var l2 ? $"L2 {l2 / 1024.0:0.#} MB" : "", c.N("L3CacheSize") is > 0 and var l3 ? $"L3 {l3 / 1024.0:0.#} MB" : "")),
                new("Soket", Real(c.S("SocketDesignation"))),
                new("Sanallaştırma", hypervisor || c.S("VirtualizationFirmwareEnabled") == "True" ? "Açık" : "Kapalı")
            ]);
    }

    static IEnumerable<Part> Graphics()
    {
        var memory = new Dictionary<string, long>();
        using (var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
            foreach (var id in all?.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)) ?? [])
                try
                {
                    using var k = all!.OpenSubKey(id);
                    if (k?.GetValue("DriverDesc") is string name && k.GetValue("HardwareInformation.qwMemorySize") is long size) memory[name] = size;
                }
                catch (System.Security.SecurityException) { }
        long Bytes(Dictionary<string, object?> g) => memory.TryGetValue(g.S("Name"), out var b) ? b : (uint)g.N("AdapterRAM");
        foreach (var g in Ask("Win32_VideoController", "Name,DriverVersion,DriverDate,AdapterRAM,PNPDeviceID").Where(g => g.S("PNPDeviceID").StartsWith(@"PCI\")).OrderByDescending(Bytes))
            yield return new("Ekran kartı", g.S("Name"),
            [
                new("Belleği", Bytes(g) > 0 ? Gb(Bytes(g)) : ""),
                new("Sürücü", g.S("Name").Contains("NVIDIA") && Nvidia.ParseWindowsVersion(g.S("DriverVersion")) is { } v ? Nvidia.Show(v) : g.S("DriverVersion")),
                new("Sürücü tarihi", Day(g.S("DriverDate")))
            ]);
    }

    static IEnumerable<Part> Memory()
    {
        var modules = Ask("Win32_PhysicalMemory", "Manufacturer,PartNumber,Capacity,Speed,ConfiguredClockSpeed,SMBIOSMemoryType");
        if (modules.Count == 0) yield break;
        var slots = Ask("Win32_PhysicalMemoryArray", "MemoryDevices,MaxCapacityEx");
        var type = modules[0].N("SMBIOSMemoryType") switch { 20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 34 => "DDR5", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4", 35 => "LPDDR5", _ => "" };
        long now = modules.Min(m => m.N("ConfiguredClockSpeed")), rated = modules.Min(m => m.N("Speed"));
        var count = slots.Sum(s => s.N("MemoryDevices"));
        var most = slots.Sum(s => s.N("MaxCapacityEx")) * 1024;
        yield return new("RAM", $"{Gb(modules.Sum(m => m.N("Capacity")))} {type}".Trim(),
        [
            new("Hız", now > 0 ? $"{now} MHz" : rated > 0 ? $"{rated} MHz" : ""),
            new("Yuva", count >= modules.Count ? $"{count} yuvanın {modules.Count} tanesi dolu" : ""),
            new("En fazla", most > 0 ? $"{Gb(most)} (BIOS'a göre)" : ""),
            .. modules.Select((m, i) => new Fact($"{i + 1}. modül", $"{Gb(m.N("Capacity"))} {Real(m.S("Manufacturer"))} {Real(m.S("PartNumber"))}".Trim()))
        ], now > 0 && rated > now ? $"RAM {rated} MHz destekliyor ama {now} MHz'de çalışıyor. BIOS'ta XMP veya EXPO ayarı varsa hızlandırabilirsin." : null);
    }

    static IEnumerable<Part> Disks()
    {
        const string storage = @"root\Microsoft\Windows\Storage";
        var letters = Ask("MSFT_Partition", "DiskNumber,DriveLetter", storage).Where(p => p.N("DriveLetter") is >= 'A' and <= 'Z').ToLookup(p => p.N("DiskNumber"), p => $"{(char)p.N("DriveLetter")}:");
        foreach (var d in Ask("MSFT_PhysicalDisk", "DeviceId,FriendlyName,MediaType,BusType,Size,HealthStatus", storage).OrderBy(d => d.N("DeviceId")))
        {
            var number = (int)d.N("DeviceId");
            var kind = d.N("MediaType") switch { 3 => "HDD", 4 => "SSD", _ => "Disk" };
            var bus = d.N("BusType") switch { 17 => "NVMe ", 11 => "SATA ", 7 => "USB ", _ => "" };
            var life = d.N("BusType") == 17 ? Sensors.DiskLife(number) : null;
            var mine = letters[number].Order().ToArray();
            long free = 0, total = 0;
            foreach (var l in mine)
                try { var i = new DriveInfo(l); free += i.AvailableFreeSpace; total += i.TotalSize; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            yield return new(mine.Length > 0 ? $"Disk {string.Join(' ', mine)}" : "Disk", d.S("FriendlyName"),
            [
                new("Tür", $"{DiskSize(d.N("Size"))} {bus}{kind}"),
                new("Boş alan", total > 0 ? $"{Text.Size(free)} / {Text.Size(total)}" : ""),
                new("Sağlık", d.N("HealthStatus") switch { 0 => "İyi", 1 => "Uyarı var", 2 => "Bozuluyor", _ => "" }),
                new("Kalan ömür", life is { } l1 ? $"%{l1.Life}" : ""),
                new("Çalışma süresi", life is { Hours: > 0 } l2 ? $"{l2.Hours.ToString("N0", Turkish)} saat" : "")
            ], d.N("HealthStatus") is 1 or 2 || life is { Life: < 10 } ? "Bu diskteki önemli dosyaları hemen yedekle." : null);
        }
    }

    static IEnumerable<Part> Screens()
    {
        var names = new Dictionary<string, string>();
        void Each(string from, string field, Func<object, string> read)
        {
            try
            {
                foreach (var m in Ask(from, "InstanceName," + field, @"root\wmi"))
                    if (m[field] is { } value && m.S("InstanceName").Split('\\') is { Length: > 1 } id && read(value) is { Length: > 0 } name) names[id[1]] = name;
            }
            catch (COMException) { }
        }
        Each("WmiMonitorConnectionParams", "VideoOutputTechnology", v => Convert.ToInt64(v) is -2147483648 or 2147483648 or 11 or 6 ? "Bilgisayarın kendi ekranı" : "");
        Each("WmiMonitorID", "UserFriendlyName", v => v is Array text ? string.Concat(text.Cast<object>().Select(c => (char)Convert.ToInt32(c)).TakeWhile(c => c != 0)).Trim() : "");

        for (uint i = 0; ; i++)
        {
            var card = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref card, 0)) yield break;
            if ((card.State & 1) == 0) continue;
            var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
            if (!EnumDisplaySettings(card.Name, -1, ref mode)) continue;
            var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            var code = EnumDisplayDevices(card.Name, 0, ref monitor, 0) && monitor.Id.Split('\\') is { Length: > 1 } parts ? parts[1] : "";
            uint best = mode.Hertz;
            var other = new DisplayMode { Size = mode.Size };
            for (var n = 0; EnumDisplaySettings(card.Name, n, ref other); n++)
                if (other.Width == mode.Width && other.Height == mode.Height) best = Math.Max(best, other.Hertz);
            yield return new("Ekran", names.GetValueOrDefault(code) ?? (monitor.Text is { Length: > 0 } generic ? generic : "Bilinmeyen ekran"),
            [
                new("Çözünürlük", $"{mode.Width} x {mode.Height}"),
                new("Yenileme hızı", $"{mode.Hertz} Hz")
            ], best > mode.Hertz + 1 ? $"Bu ekran {best} Hz destekliyor ama {mode.Hertz} Hz'de. Windows Ayarlar > Sistem > Ekran > Gelişmiş ekran'dan yükseltebilirsin." : null);
        }
    }

    static IEnumerable<Part> Network()
    {
        var cards = Ask("Win32_NetworkAdapter", "Name,NetConnectionID,Speed,NetEnabled,PNPDeviceID").Where(n => n.S("PNPDeviceID") is var id && (id.StartsWith(@"PCI\") || id.StartsWith(@"USB\")) && n.S("NetConnectionID").Length > 0).ToList();
        if (cards.Count == 0) yield break;
        var on = cards.FirstOrDefault(c => c.S("NetEnabled") == "True");
        yield return new("Ağ", on is null ? "Bağlı değil" : $"{on.S("NetConnectionID")} ile bağlı",
        [
            .. cards.Select(c => new Fact(c.S("NetConnectionID"), c.S("Name"))),
            new("Bağlantı hızı", on?.N("Speed") is > 0 and < 1_000_000_000_000 and var speed ? $"{speed / 1_000_000:0} Mbit/sn" : "")
        ]);
    }

    static IEnumerable<Part> Sound()
    {
        var names = Ask("Win32_SoundDevice", "Name,PNPDeviceID").Where(s => s.S("PNPDeviceID") is var id && (id.StartsWith(@"HDAUDIO\") || id.StartsWith(@"USB\") || id.StartsWith(@"INTELAUDIO\"))).Select(s => s.S("Name")).Distinct().ToList();
        if (names.Count == 0) yield break;
        var main = names.FirstOrDefault(n => n.Contains("Realtek")) ?? names[0];
        yield return new("Ses", main, [.. names.Where(n => n != main).Select(n => new Fact("Diğer", n))]);
    }

    static IEnumerable<Part> Battery()
    {
        if (Ask("Win32_Battery", "EstimatedChargeRemaining") is not [var b, ..]) yield break;
        var file = Path.Combine(Path.GetTempPath(), $"pil-{Guid.NewGuid():N}.xml");
        long full = 0, design = 0, cycles = 0;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), $"/batteryreport /xml /duration 1 /output \"{file}\"") { UseShellExecute = false, CreateNoWindow = true });
            if (p is not null && p.WaitForExit(15000) && File.Exists(file))
            {
                var batteries = XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "Battery").ToList();
                long Sum(string name) => batteries.Sum(e => long.TryParse(e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value, out var n) ? n : 0);
                (full, design, cycles) = (Sum("FullChargeCapacity"), Sum("DesignCapacity"), Sum("CycleCount"));
            }
        }
        finally { File.Delete(file); }
        var health = design > 0 && full > 0 ? Math.Min(100, 100 * full / design) : 0;
        yield return new("Pil", health > 0 ? $"Sağlığı %{health}" : "Takılı",
        [
            new("Şarj", $"%{b.N("EstimatedChargeRemaining")}"),
            new("Kapasite", health > 0 ? $"{(full / 1000.0).ToString("0.0", Turkish)} Wh, yeniyken {(design / 1000.0).ToString("0.0", Turkish)} Wh" : ""),
            new("Şarj döngüsü", cycles > 0 ? cycles.ToString() : "")
        ], health is > 0 and < 60 ? "Pil epey yıpranmış. Süresi çok kısaldıysa değiştirmeyi düşün." : null);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Hertz;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")] static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice found, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")] static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode found);
}
