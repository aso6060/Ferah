using System.Windows.Media;

namespace Ferah;

public enum Level { Good, Low, Bad }

public static class Levels
{
    public static readonly Brush Good = Solid(0x4F, 0xD0, 0x8A), Low = Solid(0xFD, 0xC8, 0x3A), Bad = Solid(0xFF, 0x6B, 0x61);
    static Brush Solid(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }

    public static Brush Of(Level level) => level switch { Level.Bad => Bad, Level.Low => Low, _ => Good };

    public static Level Space(long free, long total)
    {
        var part = total > 0 ? (double)free / total : 1;
        return part < 0.10 && free < 60L << 30 ? Level.Bad : part < 0.20 && free < 200L << 30 ? Level.Low : Level.Good;
    }

    public static Level Load(double percent) => percent >= 90 ? Level.Bad : percent >= 75 ? Level.Low : Level.Good;
}
