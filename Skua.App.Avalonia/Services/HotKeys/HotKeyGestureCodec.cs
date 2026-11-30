using Avalonia.Input;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Skua.App.Avalonia.Services.HotKeys;

public sealed record ParsedKeyGesture(Key Key, KeyModifiers Modifiers);

/// <summary>
/// Single source of truth for hotkey gesture parsing, canonical formatting,
/// key equivalence matching, and conflict detection across HotKeyService,
/// DialogService, and CommandPaletteWindow.
/// </summary>
public static class HotKeyGestureCodec
{
    public const string Unassigned = "Unassigned";

    public static KeyModifiers NormalizeModifiers(KeyModifiers modifiers)
        => modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift);

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftShift or Key.RightShift or
        Key.LeftAlt or Key.RightAlt;

    public static string FormatKeyName(Key key) => key switch
    {
        Key.Divide => "Divide",
        Key.Multiply => "Multiply",
        Key.Subtract => "Subtract",
        Key.Add => "Add",
        Key.Decimal => "Decimal",
        _ => key.ToString()
    };

    public static string Format(bool ctrl, bool shift, bool alt, string keyName)
        => $"{(ctrl ? "Ctrl+" : string.Empty)}{(shift ? "Shift+" : string.Empty)}{(alt ? "Alt+" : string.Empty)}{keyName}";

    public static string Format(ParsedKeyGesture gesture)
        => Format(
            gesture.Modifiers.HasFlag(KeyModifiers.Control),
            gesture.Modifiers.HasFlag(KeyModifiers.Shift),
            gesture.Modifiers.HasFlag(KeyModifiers.Alt),
            FormatKeyName(gesture.Key));

    public static bool IsKeyMatch(Key bindingKey, Key eventKey)
    {
        if (bindingKey == eventKey)
            return true;

        return (bindingKey, eventKey) switch
        {
            (Key.Subtract, Key.OemMinus) or (Key.OemMinus, Key.Subtract) => true,
            (Key.Add, Key.OemPlus) or (Key.OemPlus, Key.Add) => true,
            (Key.Decimal, Key.OemPeriod) or (Key.OemPeriod, Key.Decimal) => true,
            (Key.Divide, Key.OemQuestion) or (Key.OemQuestion, Key.Divide) => true,
            _ => false
        };
    }

    public static bool HasConflict(string candidateGesture, IEnumerable<string> usedGestures)
    {
        if (string.IsNullOrWhiteSpace(candidateGesture))
            return false;

        ParsedKeyGesture? candidateParsed = Parse(candidateGesture);
        foreach (string used in usedGestures)
        {
            if (string.Equals(used, candidateGesture, StringComparison.OrdinalIgnoreCase))
                return true;

            if (candidateParsed is not null && Parse(used) is { } usedParsed &&
                usedParsed.Modifiers == candidateParsed.Modifiers &&
                IsKeyMatch(usedParsed.Key, candidateParsed.Key))
            {
                return true;
            }
        }

        return false;
    }

    public static HotKey? ToCoreHotKey(string? gesture)
    {
        ParsedKeyGesture? parsed = Parse(gesture);
        if (parsed is null)
            return null;

        return new HotKey(
            parsed.Key.ToString(),
            parsed.Modifiers.HasFlag(KeyModifiers.Control),
            parsed.Modifiers.HasFlag(KeyModifiers.Alt),
            parsed.Modifiers.HasFlag(KeyModifiers.Shift));
    }

    public static ParsedKeyGesture? Parse(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture))
            return null;

        string remaining = gesture.Trim();
        if (remaining.Equals(Unassigned, StringComparison.OrdinalIgnoreCase))
            return null;

        KeyModifiers modifiers = KeyModifiers.None;
        while (true)
        {
            if (remaining.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase) ||
                remaining.StartsWith("Ctl+", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= KeyModifiers.Control;
                remaining = remaining[(remaining.IndexOf('+') + 1)..].TrimStart();
            }
            else if (remaining.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= KeyModifiers.Alt;
                remaining = remaining[4..].TrimStart();
            }
            else if (remaining.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= KeyModifiers.Shift;
                remaining = remaining[6..].TrimStart();
            }
            else
            {
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(remaining))
            return null;

        string keyPart = remaining.Trim();
        Key key;
        switch (keyPart.ToUpperInvariant())
        {
            case "/":
            case "DIVIDE":
            case "NUMPADDIVIDE":
            case "NUMPAD/":
            case "NUMPAD_DIVIDE":
                key = Key.Divide;
                break;

            case "*":
            case "MULTIPLY":
            case "NUMPADMULTIPLY":
            case "NUMPAD*":
            case "NUMPAD_MULTIPLY":
                key = Key.Multiply;
                break;

            case "-":
            case "SUBTRACT":
            case "NUMPADSUBTRACT":
            case "NUMPAD-":
            case "NUMPAD_SUBTRACT":
                key = Key.Subtract;
                break;

            case "+":
            case "ADD":
            case "PLUS":
            case "NUMPADADD":
            case "NUMPADPLUS":
            case "NUMPAD+":
            case "NUMPAD_ADD":
                key = Key.Add;
                break;

            case ".":
            case "DECIMAL":
            case "NUMPADDECIMAL":
            case "NUMPAD.":
            case "NUMPAD_DECIMAL":
            case "NUMPADPERIOD":
                key = Key.Decimal;
                break;

            case "NUMPAD0":
            case "NUM0":
                key = Key.NumPad0;
                break;
            case "NUMPAD1":
            case "NUM1":
                key = Key.NumPad1;
                break;
            case "NUMPAD2":
            case "NUM2":
                key = Key.NumPad2;
                break;
            case "NUMPAD3":
            case "NUM3":
                key = Key.NumPad3;
                break;
            case "NUMPAD4":
            case "NUM4":
                key = Key.NumPad4;
                break;
            case "NUMPAD5":
            case "NUM5":
                key = Key.NumPad5;
                break;
            case "NUMPAD6":
            case "NUM6":
                key = Key.NumPad6;
                break;
            case "NUMPAD7":
            case "NUM7":
                key = Key.NumPad7;
                break;
            case "NUMPAD8":
            case "NUM8":
                key = Key.NumPad8;
                break;
            case "NUMPAD9":
            case "NUM9":
                key = Key.NumPad9;
                break;

            default:
                string normalized = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(keyPart.ToLowerInvariant());
                if (normalized.Length == 1 && char.IsDigit(normalized[0]))
                    normalized = $"D{normalized}";

                if (!Enum.TryParse(normalized, true, out key) || key == Key.None)
                    return null;
                break;
        }

        return new ParsedKeyGesture(key, modifiers);
    }
}
