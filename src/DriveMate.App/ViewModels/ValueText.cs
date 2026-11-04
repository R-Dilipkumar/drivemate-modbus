using System.Globalization;
using DriveMate.Contracts;

namespace DriveMate.App.ViewModels;

internal static class ValueText
{
    public static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    /// <summary>Shows words for code values, such as "F004 Overcurrent" instead of 4.</summary>
    public static string Format(ParameterDefinition parameter, double value) =>
        parameter.ValueLabels is { } labels && labels.TryGetValue((int)value, out string? label)
            ? label
            : Format(value);

    public static bool TryParse(string text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}
