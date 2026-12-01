using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Skua.App.Avalonia.Controls;
using System.Collections.Generic;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Shared keyboard translation and popup/TextBox focus guards for host,
/// detached, and standalone client windows.
/// </summary>
public static class GameInputForwarder
{
    public static bool IsTextBoxFocused(IFocusManager? focusManager)
        => focusManager?.GetFocusedElement() is TextBox;

    public static bool TryDismissPopupOnEscape(KeyEventArgs e, params ToggleButton?[] toggles)
    {
        if (e.Key != Key.Escape)
            return false;

        foreach (ToggleButton? toggle in toggles)
        {
            if (toggle?.IsChecked == true)
            {
                toggle.IsChecked = false;
                e.Handled = true;
                return true;
            }
        }

        return false;
    }

    public static void ReleaseKeys(HashSet<Key> pressedKeys)
    {
        foreach (Key key in pressedKeys)
        {
            string keyStr = key.ToString();
            string? symbol = TryMapSpecialKeyToSymbol(key);
            string logical = !string.IsNullOrEmpty(symbol)
                ? symbol
                : (keyStr.Length == 1 && char.IsLetter(keyStr[0]) ? keyStr.ToLowerInvariant() : keyStr);
            GameHost.ForwardKey(false, keyStr, logical, false, false, false);
        }

        pressedKeys.Clear();
        GameHost.ForwardClearKeys();
    }

    public static void ForwardKeyEvent(bool down, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        string physical = e.PhysicalKey != PhysicalKey.None
            ? e.PhysicalKey.ToString()
            : e.Key.ToString();

        bool isNumPadDigit = e.Key is >= Key.NumPad0 and <= Key.NumPad9;
        string? symbol = (!string.IsNullOrEmpty(e.KeySymbol) && e.KeySymbol.Length == 1 && !char.IsControl(e.KeySymbol[0]))
            ? e.KeySymbol
            : TryMapSpecialKeyToSymbol(e.Key);

        string logical;
        if (!string.IsNullOrEmpty(symbol))
        {
            logical = (shift && !isNumPadDigit) ? ApplyShiftToSymbol(symbol) : symbol;
        }
        else
        {
            string keyStr = e.Key.ToString();
            logical = (keyStr.Length == 1 && char.IsLetter(keyStr[0]))
                ? (shift ? keyStr.ToUpperInvariant() : keyStr.ToLowerInvariant())
                : keyStr;
        }

        GameHost.ForwardKey(down, physical, logical, ctrl, shift, alt);
    }

    private static string? TryMapSpecialKeyToSymbol(Key key) => key switch
    {
        Key.D0 or Key.NumPad0 => "0",
        Key.D1 or Key.NumPad1 => "1",
        Key.D2 or Key.NumPad2 => "2",
        Key.D3 or Key.NumPad3 => "3",
        Key.D4 or Key.NumPad4 => "4",
        Key.D5 or Key.NumPad5 => "5",
        Key.D6 or Key.NumPad6 => "6",
        Key.D7 or Key.NumPad7 => "7",
        Key.D8 or Key.NumPad8 => "8",
        Key.D9 or Key.NumPad9 => "9",
        Key.Multiply => "*",
        Key.Add => "+",
        Key.Subtract => "-",
        Key.Divide => "/",
        Key.Decimal => ".",
        Key.Space => " ",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe or Key.OemBackslash => "\\",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.OemTilde => "`",
        _ => null
    };

    private static string ApplyShiftToSymbol(string symbol)
    {
        if (symbol.Length == 1 && char.IsLetter(symbol[0]))
            return symbol.ToUpperInvariant();

        return symbol switch
        {
            "1" => "!",
            "2" => "@",
            "3" => "#",
            "4" => "$",
            "5" => "%",
            "6" => "^",
            "7" => "&",
            "8" => "*",
            "9" => "(",
            "0" => ")",
            "-" => "_",
            "=" => "+",
            "[" => "{",
            "]" => "}",
            "\\" => "|",
            ";" => ":",
            "'" => "\"",
            "," => "<",
            "." => ">",
            "/" => "?",
            "`" => "~",
            _ => symbol
        };
    }
}
