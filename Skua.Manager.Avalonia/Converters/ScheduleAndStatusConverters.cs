using Avalonia.Data.Converters;
using Avalonia.Media;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Globalization;

namespace Skua.Manager.Avalonia.Converters;

public enum StatusTone
{
    Muted,
    Normal,
    Warning
}

public sealed class JobStatusBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not JobStatusKind kind)
            return Brushes.Transparent;

        string token = kind switch
        {
            JobStatusKind.Running => UiTokens.SkuaSuccessBrush,
            JobStatusKind.Scheduled => UiTokens.SkuaAccentBrush,
            JobStatusKind.Waiting => UiTokens.SkuaWarningBrush,
            JobStatusKind.Stopped => UiTokens.SkuaDangerBrush,
            _ => UiTokens.SkuaMutedTextBrush
        };
        return UiTokens.GetBrush(token, Brushes.Transparent);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ExecutionStatusBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not ExecutionStatusKind kind)
            return Brushes.Transparent;

        string part = parameter as string ?? "fg";
        string token = (kind, part) switch
        {
            (ExecutionStatusKind.Completed, "bg") => UiTokens.SkuaSuccessTintBrush,
            (ExecutionStatusKind.Completed, "border") => UiTokens.SkuaSuccessTintBorderBrush,
            (ExecutionStatusKind.Completed, _) => UiTokens.SkuaSuccessBrush,

            (ExecutionStatusKind.Failed, "bg") => UiTokens.SkuaDangerTintBrush,
            (ExecutionStatusKind.Failed, "border") => UiTokens.SkuaDangerSoftBorderBrush,
            (ExecutionStatusKind.Failed, _) => UiTokens.SkuaDangerBrush,

            (ExecutionStatusKind.Aborted, "bg") => UiTokens.SkuaWarningTintBrush,
            (ExecutionStatusKind.Aborted, "border") => UiTokens.SkuaWarningTintBorderBrush,
            (ExecutionStatusKind.Aborted, _) => UiTokens.SkuaWarningBrush,

            (ExecutionStatusKind.Running, "bg") => UiTokens.SkuaAccentTintBrush,
            (ExecutionStatusKind.Running, "border") => UiTokens.SkuaAccentTintStrongBrush,
            (ExecutionStatusKind.Running, _) => UiTokens.SkuaAccentBrush,

            (_, "bg") => UiTokens.SkuaSurfaceSubtleBrush,
            (_, "border") => UiTokens.SkuaBorderBrush,
            _ => UiTokens.SkuaMutedTextBrush
        };
        return UiTokens.GetBrush(token, Brushes.Transparent);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class LogCategoryBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not ScheduleLogCategory category)
            return Brushes.Transparent;

        string part = parameter as string ?? "fg";
        string token = (category, part) switch
        {
            (ScheduleLogCategory.Start, "bg") => UiTokens.SkuaAccentTintBrush,
            (ScheduleLogCategory.Start, _) => UiTokens.SkuaAccentBrush,

            (ScheduleLogCategory.Error, "bg") => UiTokens.SkuaDangerTintBrush,
            (ScheduleLogCategory.Error, _) => UiTokens.SkuaDangerBrush,

            (ScheduleLogCategory.Success, "bg") => UiTokens.SkuaSuccessTintBrush,
            (ScheduleLogCategory.Success, _) => UiTokens.SkuaSuccessBrush,

            (ScheduleLogCategory.Step, "bg") => UiTokens.SkuaAccentTintStrongBrush,
            (ScheduleLogCategory.Step, _) => UiTokens.SkuaAccentBrush,

            (ScheduleLogCategory.Wait or ScheduleLogCategory.Retry or ScheduleLogCategory.Stop, "bg") => UiTokens.SkuaWarningTintBrush,
            (ScheduleLogCategory.Wait or ScheduleLogCategory.Retry or ScheduleLogCategory.Stop, _) => UiTokens.SkuaWarningBrush,

            (ScheduleLogCategory.Army, "bg") => UiTokens.SkuaAccentTintBrush,
            (ScheduleLogCategory.Army, _) => UiTokens.SkuaAccentBrush,

            (ScheduleLogCategory.Client, "bg") => UiTokens.SkuaSurfaceSubtleBrush,
            (ScheduleLogCategory.Client, _) => UiTokens.SkuaMutedTextBrush,

            (_, "bg") => UiTokens.SkuaSurfaceSubtleBrush,
            (_, "badge") => UiTokens.SkuaMutedTextBrush,
            _ => UiTokens.SkuaTextBrush
        };
        return UiTokens.GetBrush(token, Brushes.Transparent);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class LogCategoryFontWeightConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? FontWeight.SemiBold : FontWeight.Normal;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StatusToneBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not StatusTone tone)
            return Brushes.Transparent;

        string token = tone switch
        {
            StatusTone.Normal => UiTokens.SkuaTextBrush,
            StatusTone.Warning => UiTokens.SkuaWarningBrush,
            _ => UiTokens.SkuaMutedTextBrush
        };
        return UiTokens.GetBrush(token, Brushes.Transparent);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
