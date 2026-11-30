using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Skua.Shared.Avalonia.Theming;
using System;

namespace Skua.Shared.Avalonia.Services;

public static class ThemeResourceApplicator
{
    public static void ApplyTitleBarTheme(Application app, bool isDark)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyTitleBarTheme(app, isDark));
            return;
        }

        ThemeVariant targetVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (app.RequestedThemeVariant != targetVariant)
            app.RequestedThemeVariant = targetVariant;

        if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (Window window in desktop.Windows.ToArray())
            {
                ApplyTitleBarTheme(window, isDark);
            }
        }
    }

    public static void ApplyTitleBarTheme(Window window, bool? isDarkTheme = null)
    {
        WindowResizeHelper.Attach(window);

        bool isDark = isDarkTheme 
            ?? (Application.Current?.RequestedThemeVariant == ThemeVariant.Light ? false :
               (Application.Current?.RequestedThemeVariant == ThemeVariant.Dark ? true :
                window.ActualThemeVariant == ThemeVariant.Dark));

        ThemeVariant targetVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (window.RequestedThemeVariant != targetVariant)
            window.RequestedThemeVariant = targetVariant;
    }

    public static void ApplyAccentBrushes(
        Application app,
        Color primary,
        Color primaryForeground,
        Color? secondary = null,
        Color? secondaryForeground = null,
        bool? isDarkTheme = null,
        Color? accentHover = null,
        Color? accentPressed = null)
    {
        SetOrUpdateColor(app.Resources, UiTokens.SkuaAccentColor, primary);
        SetOrUpdateColor(app.Resources, UiTokens.SkuaAccentForegroundColor, primaryForeground);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaAccentBrush, primary);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaAccentForegroundBrush, primaryForeground);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaAccentHoverBrush, accentHover ?? Lighten(primary, 0.1));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaAccentPressedBrush, accentPressed ?? Darken(primary, 0.12));

        ApplyFluentAccent(app, primary, primaryForeground);

        Color selectionLight = Color.FromArgb(0x33, primary.R, primary.G, primary.B);
        Color selectionDark = Color.FromArgb(0x66, primary.R, primary.G, primary.B);
        bool useDarkSelection = isDarkTheme ?? false;
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaSelectionBrush, useDarkSelection ? selectionDark : selectionLight);

        SetOrUpdateBrush(app.Resources, UiTokens.SkuaAccentTintBrush, Color.FromArgb(0x24, primary.R, primary.G, primary.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaAccentTintStrongBrush, Color.FromArgb(0x38, primary.R, primary.G, primary.B));

        Color tagBg = Color.FromArgb(0x22, primary.R, primary.G, primary.B);
        Color tagBgHover = Color.FromArgb(0x3B, primary.R, primary.G, primary.B);
        Color tagBorder = Color.FromArgb(0x4D, primary.R, primary.G, primary.B);
        Color tagBorderHover = Color.FromArgb(0x80, primary.R, primary.G, primary.B);
        Color tagText = (isDarkTheme ?? true) ? Lighten(primary, 0.18) : Darken(primary, 0.18);

        SetOrUpdateBrush(app.Resources, UiTokens.SkuaTagBackgroundBrush, tagBg);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaTagBackgroundHoverBrush, tagBgHover);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaTagBorderBrush, tagBorder);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaTagBorderHoverBrush, tagBorderHover);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaTagTextBrush, tagText);

        if (app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Light, out IThemeVariantProvider? selLightProvider) && selLightProvider is IResourceDictionary selLightDict)
        {
            SetOrUpdateBrush(selLightDict, UiTokens.SkuaSelectionBrush, selectionLight);
            SetOrUpdateBrush(selLightDict, UiTokens.SkuaTagBackgroundBrush, Color.FromArgb(0x1F, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selLightDict, UiTokens.SkuaTagBackgroundHoverBrush, Color.FromArgb(0x35, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selLightDict, UiTokens.SkuaTagBorderBrush, Color.FromArgb(0x45, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selLightDict, UiTokens.SkuaTagBorderHoverBrush, Color.FromArgb(0x75, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selLightDict, UiTokens.SkuaTagTextBrush, Darken(primary, 0.20));
        }
        if (app.Resources.ThemeDictionaries.TryGetValue(ThemeVariant.Dark, out IThemeVariantProvider? selDarkProvider) && selDarkProvider is IResourceDictionary selDarkDict)
        {
            SetOrUpdateBrush(selDarkDict, UiTokens.SkuaSelectionBrush, selectionDark);
            SetOrUpdateBrush(selDarkDict, UiTokens.SkuaTagBackgroundBrush, Color.FromArgb(0x22, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selDarkDict, UiTokens.SkuaTagBackgroundHoverBrush, Color.FromArgb(0x3B, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selDarkDict, UiTokens.SkuaTagBorderBrush, Color.FromArgb(0x4D, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selDarkDict, UiTokens.SkuaTagBorderHoverBrush, Color.FromArgb(0x80, primary.R, primary.G, primary.B));
            SetOrUpdateBrush(selDarkDict, UiTokens.SkuaTagTextBrush, Lighten(primary, 0.18));
        }
    }

    public static void ApplyAccentBrushes(
        Application app,
        string? accentHex = null,
        string? accentForegroundHex = null,
        string? secondaryHex = null,
        string? secondaryForegroundHex = null,
        string fallbackAccentHex = "#0078D4",
        bool? isDarkTheme = null)
    {
        Color primary = ParseColorSafe(accentHex, GetResourceColor(app, UiTokens.SkuaAccentColor, fallbackAccentHex));
        Color primaryForeground = ParseColorSafe(accentForegroundHex, GetResourceColor(app, UiTokens.SkuaAccentForegroundColor, "#FFFFFFFF"));
        Color secondary = ParseColorSafe(secondaryHex, primary);
        Color secondaryForeground = ParseColorSafe(secondaryForegroundHex, primaryForeground);

        ApplyAccentBrushes(app, primary, primaryForeground, secondary, secondaryForeground, isDarkTheme);
    }

    private static readonly string[] FluentOnAccentBrushKeys =
    [
        "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed",
        "CheckBoxCheckGlyphForegroundIndeterminate", "CheckBoxCheckGlyphForegroundIndeterminatePointerOver", "CheckBoxCheckGlyphForegroundIndeterminatePressed",
        "RadioButtonCheckGlyphFill", "RadioButtonCheckGlyphFillPointerOver", "RadioButtonCheckGlyphFillPressed",
        "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed",
        "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed"
    ];

    private static void ApplyFluentAccent(Application app, Color primary, Color primaryForeground)
    {
        foreach (string key in FluentOnAccentBrushKeys)
            SetOrUpdateBrush(app.Resources, key, primaryForeground);

        SetOrUpdateColor(app.Resources, "SystemAccentColor", primary);
        SetOrUpdateColor(app.Resources, "SystemAccentColorLight1", Lighten(primary, 0.1));
        SetOrUpdateColor(app.Resources, "SystemAccentColorLight2", Lighten(primary, 0.2));
        SetOrUpdateColor(app.Resources, "SystemAccentColorLight3", Lighten(primary, 0.3));
        SetOrUpdateColor(app.Resources, "SystemAccentColorDark1", Darken(primary, 0.15));
        SetOrUpdateColor(app.Resources, "SystemAccentColorDark2", Darken(primary, 0.3));
        SetOrUpdateColor(app.Resources, "SystemAccentColorDark3", Darken(primary, 0.45));
    }

    private static void SetOrUpdateBrush(IResourceDictionary dict, string key, Color color)
    {
        if (dict.TryGetValue(key, out object? existing) && existing is SolidColorBrush brush)
        {
            if (brush.Color != color)
                brush.Color = color;
        }
        else
        {
            dict[key] = new SolidColorBrush(color);
        }
    }

    private static void SetOrUpdateColor(IResourceDictionary dict, string key, Color color)
    {
        if (dict.TryGetValue(key, out object? existing) && existing is Color c && c == color)
            return;

        dict[key] = color;
    }

    private static Color Lighten(Color color, double amount)
        => VsCodeThemeLoader.ShiftColor(color, amount);

    private static Color Darken(Color color, double amount)
        => VsCodeThemeLoader.ShiftColor(color, -amount);

    public static void ApplyVsCodePalette(Application app, VsCodeThemePalette palette)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyVsCodePalette(app, palette));
            return;
        }

        ThemeVariant targetVariant = palette.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaPageBrush, palette.Page);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaSurfaceBrush, palette.Surface);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaSurfaceAltBrush, palette.SurfaceAlt);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaSurfaceSubtleBrush, palette.SurfaceSubtle);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaNavHoverBrush, palette.NavHover);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaPressedBrush, palette.Pressed);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaSelectionBrush, palette.Selection);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaBorderBrush, palette.Border);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaBorderStrongBrush, palette.BorderStrong);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaWindowBorderBrush, palette.WindowBorder);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaTextBrush, palette.Text);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaMutedTextBrush, palette.MutedText);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaSuccessBrush, palette.Success);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaWarningBrush, palette.Warning);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaScrollThumbBrush, palette.ScrollThumb);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaScrollThumbHoverBrush, palette.ScrollThumbHover);
        SetOrUpdateThemeBrush(app, targetVariant, UiTokens.SkuaScrollThumbPressedBrush, palette.ScrollThumbPressed);

        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerBrush, palette.Danger);
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerHoverBrush, Darken(palette.Danger, 0.12));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerPressedBrush, Darken(palette.Danger, 0.22));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerForegroundBrush, VsCodeThemeLoader.GetContrastForeground(palette.Danger));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerTintBrush, Color.FromArgb(0x1F, palette.Danger.R, palette.Danger.G, palette.Danger.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerTintStrongBrush, Color.FromArgb(0x33, palette.Danger.R, palette.Danger.G, palette.Danger.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaDangerSoftBorderBrush, Color.FromArgb(0x73, palette.Danger.R, palette.Danger.G, palette.Danger.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaSuccessTintBrush, Color.FromArgb(0x1F, palette.Success.R, palette.Success.G, palette.Success.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaSuccessTintBorderBrush, Color.FromArgb(0x59, palette.Success.R, palette.Success.G, palette.Success.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaWarningTintBrush, Color.FromArgb(0x1F, palette.Warning.R, palette.Warning.G, palette.Warning.B));
        SetOrUpdateBrush(app.Resources, UiTokens.SkuaWarningTintBorderBrush, Color.FromArgb(0x59, palette.Warning.R, palette.Warning.G, palette.Warning.B));
    }

    private static void SetOrUpdateThemeBrush(Application app, ThemeVariant variant, string key, Color color)
    {
        if (app.TryGetResource(key, variant, out object? res) && res is SolidColorBrush brush)
        {
            if (brush.Color != color)
                brush.Color = color;
            return;
        }

        if (app.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? provider) &&
            provider is IResourceDictionary dict)
        {
            SetOrUpdateBrush(dict, key, color);
        }
    }

    private static Color ParseColorSafe(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;

        return Color.TryParse(hex, out Color parsed) ? parsed : fallback;
    }

    private static Color GetResourceColor(Application app, string resourceKey, string fallbackHex)
    {
        if (app.Resources.TryGetValue(resourceKey, out object? value))
        {
            if (value is Color c)
                return c;
            if (value is SolidColorBrush b)
                return b.Color;
            if (value is string s && Color.TryParse(s, out Color parsed))
                return parsed;
        }

        return Color.TryParse(fallbackHex, out Color fallback)
            ? fallback
            : Color.FromArgb(255, 16, 185, 129);
    }

    public static void AttachThemeService(
        Application app,
        Core.Interfaces.IThemeService themeService,
        Action<AvaloniaThemeService>? onApplied = null)
    {
        void Apply(object? themeArg = null, Core.Models.ColorScheme? scheme = null)
        {
            bool isDark = themeService.IsDarkTheme;
            ThemeVariant targetVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
            if (app.RequestedThemeVariant != targetVariant)
                app.RequestedThemeVariant = targetVariant;

            if (themeService is AvaloniaThemeService ats)
            {
                ApplyVsCodePalette(app, ats.ActivePalette);
                ApplyUiDensity(app, ats.IsComfortableDensity);
                ApplyTitleBarTheme(app, isDark);
                ApplyAccentBrushes(
                    app,
                    ats.PrimaryColor,
                    ats.PrimaryForegroundColor,
                    ats.SecondaryColor,
                    ats.SecondaryForegroundColor,
                    isDarkTheme: isDark,
                    accentHover: ats.UseThemeAccentColor ? ats.ActivePalette.AccentHover : null,
                    accentPressed: ats.UseThemeAccentColor ? ats.ActivePalette.AccentPressed : null);
                onApplied?.Invoke(ats);
                return;
            }

            ApplyTitleBarTheme(app, isDark);
            if (scheme == Core.Models.ColorScheme.PrimaryForeground)
                ApplyAccentBrushes(app, accentForegroundHex: themeArg?.ToString(), isDarkTheme: isDark);
            else
                ApplyAccentBrushes(app, accentHex: themeArg?.ToString() ?? themeService.SelectedColor?.ToString(), isDarkTheme: isDark);
        }

        themeService.ThemeChanged += theme => Apply(themeArg: theme);
        themeService.SchemeChanged += (scheme, color) => Apply(themeArg: color, scheme: scheme);
        Apply();
    }

    public static void ApplyUiDensity(Application app, bool comfortable)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyUiDensity(app, comfortable));
            return;
        }

        double titleBarHeight = comfortable ? 35.0 : 30.0;
        IResourceDictionary res = app.Resources;
        res[UiTokens.UiTitleBarHeight] = titleBarHeight;
        res[UiTokens.UiTabBarHeight] = comfortable ? 35.0 : 25.0;
        res[UiTokens.UiActivityBarWidth] = comfortable ? 48.0 : 36.0;
        res[UiTokens.UiActivityItemSize] = comfortable ? 40.0 : 30.0;
        res[UiTokens.UiActivityIconSize] = comfortable ? 24.0 : 18.0;
        res[UiTokens.UiControlHeight] = comfortable ? 32.0 : 28.0;
        res[UiTokens.UiSmallControlHeight] = comfortable ? 28.0 : 24.0;
        res[UiTokens.UiChipHeight] = comfortable ? 24.0 : 20.0;
        res[UiTokens.UiMenuItemHeight] = comfortable ? 28.0 : 26.0;
        res[UiTokens.UiListItemMinHeight] = comfortable ? 28.0 : 26.0;
        res[UiTokens.UiScrollbarSize] = comfortable ? 8.0 : 6.0;

        res[UiTokens.UiFontMicro] = 10.0;
        res[UiTokens.UiFontSmall] = comfortable ? 12.0 : 11.0;
        res[UiTokens.UiFontBody] = comfortable ? 13.0 : 12.0;
        res[UiTokens.UiFontHeading] = 14.0;
        res[UiTokens.UiFontDisplay] = 18.0;

        res[UiTokens.UiGap2xs] = comfortable ? 4.0 : 2.0;
        res[UiTokens.UiGapXs] = comfortable ? 6.0 : 4.0;
        res[UiTokens.UiGapSm] = comfortable ? 8.0 : 6.0;
        res[UiTokens.UiGapMd] = comfortable ? 10.0 : 8.0;
        res[UiTokens.UiGapBase] = comfortable ? 12.0 : 10.0;
        res[UiTokens.UiGapLg] = comfortable ? 16.0 : 12.0;
        res[UiTokens.UiGapXl] = comfortable ? 20.0 : 16.0;

        res[UiTokens.UiPaddingXs] = comfortable ? new Thickness(6) : new Thickness(4);
        res[UiTokens.UiPaddingSm] = comfortable ? new Thickness(8) : new Thickness(6);
        res[UiTokens.UiCardPadding] = comfortable ? new Thickness(14) : new Thickness(10);
        res[UiTokens.UiCardCompactPadding] = comfortable ? new Thickness(14, 12) : new Thickness(12, 10);
        res[UiTokens.UiPaddingLg] = comfortable ? new Thickness(16) : new Thickness(12);
        res[UiTokens.UiControlPadding] = comfortable ? new Thickness(12, 0) : new Thickness(10, 0);
        res[UiTokens.UiButtonPadding] = comfortable ? new Thickness(12, 0) : new Thickness(8, 0);

        if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (Window window in desktop.Windows.ToArray())
            {
                if (window.ExtendClientAreaToDecorationsHint)
                    window.ExtendClientAreaTitleBarHeightHint = titleBarHeight;
            }
        }
    }
}
