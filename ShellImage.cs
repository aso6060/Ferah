using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ferah;

public sealed class ShellImage : Image
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(ShellImage), new(null, (d, _) => ((ShellImage)d).Request()));

    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }

    public bool Thumbnail { get; set; }

    public static readonly DependencyProperty HasImageProperty = DependencyProperty.Register(nameof(HasImage), typeof(bool), typeof(ShellImage), new(false));
    public bool HasImage { get => (bool)GetValue(HasImageProperty); private set => SetValue(HasImageProperty, value); }

    void Show(ImageSource? image) { Source = image; HasImage = image is not null; }

    const int MaxCached = 600;
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();
    static readonly BlockingCollection<(ShellImage Target, string Path)> Queue = new(new ConcurrentStack<(ShellImage, string)>());

    static ShellImage()
    {
        for (var i = 0; i < 2; i++)
        {
            var t = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    void Request()
    {
        Show(null);
        if (string.IsNullOrEmpty(Path)) return;
        if (Cache.TryGetValue(Path, out var ready)) Show(ready);
        else Queue.Add((this, Path));
    }

    static void Work()
    {
        foreach (var (target, path) in Queue.GetConsumingEnumerable())
        {
            string? wanted = null;
            try { target.Dispatcher.Invoke(() => wanted = target.Path); }
            catch (Exception) { return; }
            if (wanted != path) continue;
            if (!Cache.TryGetValue(path, out var image))
            {
                image = Load(path, target.Thumbnail);
                if (Cache.Count > MaxCached) Cache.Clear();
                Cache[path] = image;
            }
            target.Dispatcher.BeginInvoke(() => { if (target.Path == path) target.Show(image); });
        }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(System.Drawing.Size size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr handle, int size, out Bitmap info);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapHeader header, uint usage);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [StructLayout(LayoutKind.Sequential)]
    struct Bitmap { public int Type, Width, Height, Stride; public ushort Planes, Bits; public IntPtr Data; }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapHeader { public int Size, Width, Height; public ushort Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; int _mask0, _mask1, _mask2; }

    public static ImageSource? Load(string path, bool thumbnail)
    {
        var isFile = File.Exists(path);
        var used = isFile && thumbnail ? DiskScan.AccessTime(path) : null;
        var handle = IntPtr.Zero;
        IShellItemImageFactory? item = null;
        try
        {
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out item) != 0 || item is null) return null;
            if ((!thumbnail || Draw(item, 0, out handle) != 0 || handle == IntPtr.Zero) && Draw(item, 4, out handle) != 0 || handle == IntPtr.Zero) return null;
            return Convert(handle);
        }
        catch (Exception) { return null; }
        finally
        {
            if (handle != IntPtr.Zero) DeleteObject(handle);
            if (item is not null) Marshal.ReleaseComObject(item);
            if (used is { } time) DiskScan.RestoreAccessTime(path, time);
        }
    }

    static int Draw(IShellItemImageFactory item, int flags, out IntPtr handle)
    {
        const int Pending = unchecked((int)0x8000000A);
        for (var tries = 0; ; tries++)
        {
            var result = item.GetImage(new(64, 64), flags, out handle);
            if (result != Pending || tries == 40) return result;
            Thread.Sleep(50);
        }
    }

    static BitmapSource? Convert(IntPtr handle)
    {
        if (GetObject(handle, Marshal.SizeOf<Bitmap>(), out var info) == 0 || info.Width <= 0 || info.Height == 0) return null;
        int w = info.Width, h = Math.Abs(info.Height);
        var pixels = new byte[w * h * 4];
        var header = new BitmapHeader { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        var dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, handle, 0, (uint)h, pixels, ref header, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        var hasAlpha = false;
        for (var i = 3; i < pixels.Length && !hasAlpha; i += 4) hasAlpha = pixels[i] != 0;
        var image = BitmapSource.Create(w, h, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, w * 4);
        image.Freeze();
        return image;
    }
}
