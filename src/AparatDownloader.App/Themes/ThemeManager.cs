using System;
using System.Windows;
using System.Windows.Media;

namespace AparatDownloader.App.Themes;

public static class ThemeManager
{
    public static bool IsDark { get; private set; }

    public static void ApplyTheme(bool isDark)
    {
        IsDark = isDark;
        ResourceDictionary res = Application.Current.Resources;

        if (!isDark)
        {
            // Default Theme: Ivory Light (Zero generic blue anywhere)
            SetBrush(res, "BgCanvasBrush", "#FAF8F3");
            SetBrush(res, "BgIvoryBrush", "#F4F1E9");
            SetBrush(res, "BgCardBrush", "#FFFFFF");
            SetBrush(res, "BgInputBrush", "#FFFFFF");
            SetBrush(res, "BgZebraBrush", "#F4F1E9");
            SetBrush(res, "BorderSilverBrush", "#D9DDE2");
            SetBrush(res, "BorderStrongBrush", "#B8BEC8");
            SetBrush(res, "NavyDeepBrush", "#101B2B");
            SetBrush(res, "NavySoftBrush", "#1B2A40");
            SetBrush(res, "GoldAccentBrush", "#C5A46D");
            SetBrush(res, "GoldDarkBrush", "#8C6D3B");
            SetBrush(res, "GoldDeepBrush", "#6E542B");
            SetBrush(res, "TextPrimaryBrush", "#101B2B");
            SetBrush(res, "TextMutedBrush", "#566070");
            SetBrush(res, "TextOnNavyBrush", "#F4F1E9");
            SetBrush(res, "SuccessBrush", "#15803D");
            SetBrush(res, "ErrorBrush", "#B91C1C");
            SetBrush(res, "WarningBrush", "#B45309");
        }
        else
        {
            // Optional Theme: Midnight Navy Dark
            SetBrush(res, "BgCanvasBrush", "#0B1320");
            SetBrush(res, "BgIvoryBrush", "#101B2B");
            SetBrush(res, "BgCardBrush", "#101B2B");
            SetBrush(res, "BgInputBrush", "#162338");
            SetBrush(res, "BgZebraBrush", "#162338");
            SetBrush(res, "BorderSilverBrush", "#26354D");
            SetBrush(res, "BorderStrongBrush", "#334766");
            SetBrush(res, "NavyDeepBrush", "#101B2B");
            SetBrush(res, "NavySoftBrush", "#1B2A40");
            SetBrush(res, "GoldAccentBrush", "#C5A46D");
            SetBrush(res, "GoldDarkBrush", "#C5A46D");
            SetBrush(res, "GoldDeepBrush", "#E2C99B");
            SetBrush(res, "TextPrimaryBrush", "#F4F1E9");
            SetBrush(res, "TextMutedBrush", "#A8B2C1");
            SetBrush(res, "TextOnNavyBrush", "#F4F1E9");
            SetBrush(res, "SuccessBrush", "#22C55E");
            SetBrush(res, "ErrorBrush", "#EF4444");
            SetBrush(res, "WarningBrush", "#F59E0B");
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }
}
