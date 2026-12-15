using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Ferah;

public sealed record NvidiaGpu(string Name, Version Installed);

public sealed record NvidiaDriver(Version Version, Uri Url, string SizeText, DateTime? Released);

public static partial class Nvidia
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        return c;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    public static NvidiaGpu? FindGpu()
    {
        const string displayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
        using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
        foreach (var model in pci?.GetSubKeyNames().Where(n => n.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase)) ?? [])
        {
            using var modelKey = pci!.OpenSubKey(model);
            foreach (var instance in modelKey?.GetSubKeyNames() ?? [])
            {
                using var device = modelKey!.OpenSubKey(instance);
                if (device?.GetValue("Driver") is not string driver || !driver.StartsWith(displayClass, StringComparison.OrdinalIgnoreCase)) continue;
                if (CM_Locate_DevNodeW(out _, $@"PCI\{model}\{instance}", 0) != 0) continue;
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver);
                if (key?.GetValue("DriverDesc") is string name && key.GetValue("DriverVersion") is string raw && ParseWindowsVersion(raw) is { } version)
                    return new(name.Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase).Trim(), version);
            }
        }
        return null;
    }

    public static Version? ParseWindowsVersion(string raw)
    {
        var digits = raw.Replace(".", "");
        return digits.Length >= 5 && int.TryParse(digits[^5..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? new(n / 100, n % 100) : null;
    }

    public static string Show(Version v) => $"{v.Major}.{v.Minor:00}";

    public static async Task<NvidiaDriver?> FindLatestAsync(string gpuName)
    {
        var products = XDocument.Parse(await Http.GetStringAsync("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3"));
        var ids = products.Descendants("LookupValue")
            .Where(v => string.Equals(v.Element("Name")?.Value.Trim(), gpuName, StringComparison.OrdinalIgnoreCase))
            .Select(v => v.Element("Value")?.Value).OfType<string>().Distinct().ToArray();
        if (ids.Length != 1 || !int.TryParse(ids[0], out var id)) return null;

        var os = Environment.OSVersion.Version.Build >= 22000 ? 135 : 57;
        return ParseLookup(await Http.GetStringAsync(
            "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup" +
            $"&pfid={id}&osID={os}&languageCode=1033&isWHQL=1&dch=1&upCRD=0&sort1=0&numberOfResults=1"));
    }

    public static NvidiaDriver? ParseLookup(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("IDS", out var all) || all.ValueKind != JsonValueKind.Array || all.GetArrayLength() == 0) return null;
        var info = all[0].GetProperty("downloadInfo");
        string Get(string name) => info.TryGetProperty(name, out var v) ? Uri.UnescapeDataString(v.ToString()) : "";
        var number = VersionText().Match(Get("Version"));
        if (!number.Success || !Uri.TryCreate(Get("DownloadURL"), UriKind.Absolute, out var url) || !IsOfficial(url)) return null;
        DateTime? released = DateTime.TryParse(Get("ReleaseDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        return new(new(int.Parse(number.Groups[1].Value), int.Parse(number.Groups[2].Value)), url, Get("DownloadURLFileSize"), released);
    }

    [GeneratedRegex(@"^(\d{3,4})\.(\d{2})$")]
    private static partial Regex VersionText();

    public static bool IsOfficial(Uri url) =>
        url.Scheme == Uri.UriSchemeHttps && url.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        (url.Host == "download.nvidia.com" || url.Host.EndsWith(".download.nvidia.com", StringComparison.Ordinal));

    public static async Task DownloadAsync(Uri url, string path, Action<long, long> progress, CancellationToken cancel)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        const long spare = 4L << 30;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var free = new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
        if (free < total + spare)
            throw new IOException($"Yeterli yer yok: {Text.Size(total + spare)} gerekiyor, {Text.Size(free)} boş. Önce Temizle sekmesinden yer aç.");
        try
        {
            await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancel);
                var buffer = new byte[1 << 20];
                long done = 0;
                for (int n; (n = await stream.ReadAsync(buffer, cancel)) > 0;)
                {
                    await file.WriteAsync(buffer.AsMemory(0, n), cancel);
                    progress(done += n, total);
                }
                if (total > 0 && done != total) throw new IOException("İndirme yarım kaldı, tekrar dene.");
            }
        }
        catch { File.Delete(path); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustFile { public int Size; public IntPtr Path; public IntPtr Handle; public IntPtr Subject; }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public int Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Union; public IntPtr File;
        public uint StateAction; public IntPtr State, Url; public uint Flags, UiContext; public IntPtr Signature;
    }

    [DllImport("wintrust.dll")]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);

    public static bool IsSignedByNvidia(string path)
    {
        var name = Marshal.StringToHGlobalUni(path);
        var file = new TrustFile { Size = Marshal.SizeOf<TrustFile>(), Path = name };
        var pointer = Marshal.AllocHGlobal(file.Size);
        try
        {
            Marshal.StructureToPtr(file, pointer, false);
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), Ui = 2, Union = 1, File = pointer };
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0) return false;
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName, false) == "NVIDIA Corporation";
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
        finally { Marshal.FreeHGlobal(pointer); Marshal.FreeHGlobal(name); }
    }
}
