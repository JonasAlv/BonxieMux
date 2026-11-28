using System;

namespace Skua.Core.Interfaces;

/// <summary>
/// Declarative token marking an option property or field as governed by Streamer Mode.
/// When Streamer Mode is active, the option is forced to <see cref="ForcedValue"/> and
/// automatically restored to the user's original value when Streamer Mode is disabled.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
public sealed class StreamerModeOverrideAttribute : Attribute
{
    public object? ForcedValue { get; }
    public string? Reason { get; }

    public StreamerModeOverrideAttribute(object? forcedValue, string? reason = null)
    {
        ForcedValue = forcedValue;
        Reason = reason;
    }
}
