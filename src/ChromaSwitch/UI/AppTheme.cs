using System.Windows;
using System.Windows.Media;

namespace ChromaSwitch.UI;

public static class AppTheme
{
    public static void Apply(bool light)
    {
        string[] keys = ["Bg0", "Bg1", "Surface", "Surface2", "Surface3", "Stroke", "StrokeStrong", "Text", "Text2", "Text3", "Accent", "Accent2"];
        string[] colors = light ? ["#F3F5FA", "#E9EDF5", "#FFFFFF", "#EDF1F8", "#DEE6F4", "#D7DFEC", "#9BAECB", "#202C42", "#4C5E79", "#647590", "#5269AC", "#9B6040"] : ["#141421", "#1A1D32", "#232B49", "#2E395F", "#404F80", "#333F65", "#687AB3", "#F5F5FC", "#C4CBE4", "#99A6CB", "#94A3FA", "#ED9D68"];
        for (int i = 0; i < keys.Length; i++)
            Set(keys[i] + "Brush", colors[i]);
        Set("GoodBrush", light ? "#376B57" : "#88D4B6");
        Set("WarnBrush", light ? "#805E27" : "#E0C18E");
        Set("BadBrush", light ? "#A84256" : "#E79AA7");
        Set("InfoBrush", light ? "#516791" : "#A8BFDF");
        Set("ActionBrush", light ? "#5269AC" : "#ED9D68");
        Set("GoodSoftBrush", light ? "#18376B57" : "#1888D4B6");
        Set("WarnSoftBrush", light ? "#18805E27" : "#18E0C18E");
        Set("BadSoftBrush", light ? "#18A84256" : "#18E79AA7");
        Set("InfoSoftBrush", light ? "#18516791" : "#18A8BFDF");
        Set("OnActionBrush", light ? "#FFFFFF" : "#182238");
        Set("OnAccentBrush", light ? "#FFFFFF" : "#182238");
        Set("AccentSoftBrush", light ? "#205269AC" : "#2294A3FA");
    }

    static void Set(string key, string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }
}
