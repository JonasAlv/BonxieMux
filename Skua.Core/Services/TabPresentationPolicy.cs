using Skua.Core.Interfaces;

namespace Skua.Core.Services;

public enum TabVisibilityMode
{
    DockedActive = 0,
    DockedBackground = 1,
    GridActive = 2,
    GridInactive = 3,
    HostMinimized = 4
}

public readonly record struct TabPresentationContext(
    TabVisibilityMode Visibility,
    bool IsStandaloneOrDetached,
    bool IsWindowVisible,
    bool IsWindowFocused,
    bool ManualHeadless);

public readonly record struct EffectivePresentationState(
    bool IsShown,
    bool IsFocusedTab,
    bool IsFocusedGridTile,
    bool ForegroundFocused,
    bool AutoHeadless,
    bool EffectiveHeadless,
    bool EffectiveMuted,
    bool ShouldRenderHosted);

public static class TabPresentationPolicy
{
    public static bool IsShownMode(TabVisibilityMode mode) =>
        mode is TabVisibilityMode.DockedActive or TabVisibilityMode.GridActive or TabVisibilityMode.GridInactive;

    public static EffectivePresentationState Evaluate(TabPresentationContext ctx, IScriptOption options)
    {
        TabVisibilityMode effectiveVisibility = ctx.IsWindowVisible
            ? (ctx.IsStandaloneOrDetached ? TabVisibilityMode.DockedActive : ctx.Visibility)
            : TabVisibilityMode.HostMinimized;

        bool isShown = ctx.IsWindowVisible && (ctx.IsStandaloneOrDetached || IsShownMode(ctx.Visibility));
        bool isFocusedTab = ctx.IsWindowFocused
            && effectiveVisibility is TabVisibilityMode.DockedActive or TabVisibilityMode.GridActive;
        bool isFocusedGridTile = ctx.IsWindowFocused
            && !ctx.IsStandaloneOrDetached
            && effectiveVisibility is TabVisibilityMode.GridActive or TabVisibilityMode.GridInactive;
        bool foregroundFocused = isShown && ctx.IsWindowFocused;

        bool autoHeadless = false;
        if (options.AutoHeadless)
        {
            bool excluded = (options.AutoHeadlessExcludeFocused && isFocusedTab)
                || (options.AutoHeadlessExcludeGridView && isFocusedGridTile);
            autoHeadless = !excluded;
        }

        bool effectiveHeadless = ctx.ManualHeadless || autoHeadless;

        bool effectiveMuted = false;
        if (options.AutoMute)
        {
            bool muteExcluded = (options.AutoMuteExcludeFocused && isFocusedTab)
                || (options.AutoMuteExcludeGridView && isFocusedGridTile);
            effectiveMuted = !muteExcluded;
        }

        bool shouldRenderHosted = isShown && !effectiveHeadless;

        return new EffectivePresentationState(
            isShown,
            isFocusedTab,
            isFocusedGridTile,
            foregroundFocused,
            autoHeadless,
            effectiveHeadless,
            effectiveMuted,
            shouldRenderHosted);
    }
}
