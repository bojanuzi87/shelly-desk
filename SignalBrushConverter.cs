using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ShellyDesk;

public sealed class SignalBrushConverter : IValueConverter
{
    private static readonly Color[] Colors =
    [
        Color.FromRgb(255, 104, 110),
        Color.FromRgb(255, 156, 80),
        Color.FromRgb(249, 215, 83),
        Color.FromRgb(171, 224, 96),
        Color.FromRgb(80, 218, 147)
    ];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not int percent) return Brushes.SlateGray;
        var position = Math.Clamp(percent, 0, 100) * (Colors.Length - 1) / 100d;
        var section = Math.Min((int)position, Colors.Length - 2);
        var first = Colors[section];
        var second = Colors[section + 1];
        var mix = position - section;
        byte Blend(byte a, byte b) => (byte)Math.Round(a + (b - a) * mix);
        var brush = new SolidColorBrush(Color.FromRgb(Blend(first.R, second.R), Blend(first.G, second.G), Blend(first.B, second.B)));
        brush.Freeze();
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
