using System.Globalization;

namespace DriveMate.App.ViewModels;

internal static class ValueText
{
    public static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    public static bool TryParse(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}
