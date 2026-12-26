using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace SignalDx;

static class ThemeService
{
    public const string Dark = "Dark";
    public const string Light = "Light";

    public static event Action? Changed;

    public static bool IsLight { get; private set; }

    public static string Normalize(string? theme) =>
        string.Equals(theme, Light, StringComparison.OrdinalIgnoreCase) ? Light : Dark;

    public static void ApplySaved(string? theme) => Apply(Normalize(theme));

    public static void Apply(string? theme)
    {
        bool light = Normalize(theme) == Light;
        IsLight = light;
        if (Application.Current is null) return;

        Application.Current.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        Set("BgBrush", light ? "#F3F6FA" : "#0B1220");
        Set("PanelBrush", light ? "#FFFFFF" : "#121A2B");
        Set("FieldBrush", light ? "#FFFFFF" : "#0E1626");
        Set("BorderBrush", light ? "#C3CEDC" : "#1C2940");
        Set("TextBrush", light ? "#111111" : "#C5D0DE");
        Set("MutedBrush", light ? "#3A4758" : "#8EA0B8");
        Set("AccentBrush", light ? "#0C6F8A" : "#3FC0E0");
        Set("CqBrush", light ? "#8A6800" : "#F2C14E");
        Set("GoodBrush", light ? "#1A7A42" : "#7DFFB3");
        Set("BrightTextBrush", light ? "#111111" : "#E7EEF6");
        Changed?.Invoke();
    }

    static void Set(string key, string hex)
    {
        if (Application.Current is null) return;
        Application.Current.Resources[key] = new SolidColorBrush(Color.Parse(hex));
    }
}
