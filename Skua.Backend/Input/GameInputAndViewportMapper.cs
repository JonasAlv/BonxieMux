using System;
using System.Collections.Generic;

namespace Skua.Backend.Input;

/// <summary>
/// Pure input key→evdev translation and 960:550 viewport coordinate/size projection
/// shared across host and child game viewports.
/// </summary>
public static class GameInputAndViewportMapper
{
    public const double NativeGameAspect = 960.0 / 550.0;

    private static readonly Dictionary<string, uint> s_evdevKeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Escape"] = 1,
        ["Digit1"] = 2, ["D1"] = 2, ["1"] = 2,
        ["Digit2"] = 3, ["D2"] = 3, ["2"] = 3,
        ["Digit3"] = 4, ["D3"] = 4, ["3"] = 4,
        ["Digit4"] = 5, ["D4"] = 5, ["4"] = 5,
        ["Digit5"] = 6, ["D5"] = 6, ["5"] = 6,
        ["Digit6"] = 7, ["D6"] = 7, ["6"] = 7,
        ["Digit7"] = 8, ["D7"] = 8, ["7"] = 8,
        ["Digit8"] = 9, ["D8"] = 9, ["8"] = 9,
        ["Digit9"] = 10, ["D9"] = 10, ["9"] = 10,
        ["Digit0"] = 11, ["D0"] = 11, ["0"] = 11,
        ["Minus"] = 12, ["OemMinus"] = 12, ["-"] = 12,
        ["Equal"] = 13, ["OemPlus"] = 13, ["="] = 13,
        ["Backspace"] = 14, ["Back"] = 14,
        ["Tab"] = 15,
        ["Q"] = 16, ["W"] = 17, ["E"] = 18, ["R"] = 19, ["T"] = 20, ["Y"] = 21, ["U"] = 22, ["I"] = 23, ["O"] = 24, ["P"] = 25,
        ["BracketLeft"] = 26, ["OemOpenBrackets"] = 26, ["["] = 26,
        ["BracketRight"] = 27, ["OemCloseBrackets"] = 27, ["]"] = 27,
        ["Enter"] = 28, ["Return"] = 28,
        ["ControlLeft"] = 29, ["LeftCtrl"] = 29,
        ["A"] = 30, ["S"] = 31, ["D"] = 32, ["F"] = 33, ["G"] = 34, ["H"] = 35, ["J"] = 36, ["K"] = 37, ["L"] = 38,
        ["Semicolon"] = 39, ["OemSemicolon"] = 39, [";"] = 39,
        ["Quote"] = 40, ["OemQuotes"] = 40, ["'"] = 40,
        ["Backquote"] = 41, ["OemTilde"] = 41, ["`"] = 41,
        ["ShiftLeft"] = 42, ["LeftShift"] = 42,
        ["Backslash"] = 43, ["OemPipe"] = 43, ["\\"] = 43,
        ["Z"] = 44, ["X"] = 45, ["C"] = 46, ["V"] = 47, ["B"] = 48, ["N"] = 49, ["M"] = 50,
        ["Comma"] = 51, ["OemComma"] = 51, [","] = 51,
        ["Period"] = 52, ["OemPeriod"] = 52, ["."] = 52,
        ["Slash"] = 53, ["OemQuestion"] = 53, ["/"] = 53,
        ["ShiftRight"] = 54, ["RightShift"] = 54,
        ["NumpadMultiply"] = 55, ["Multiply"] = 55,
        ["AltLeft"] = 56, ["LeftAlt"] = 56,
        ["Space"] = 57, [" "] = 57,
        ["CapsLock"] = 58, ["Capital"] = 58,
        ["F1"] = 59, ["F2"] = 60, ["F3"] = 61, ["F4"] = 62, ["F5"] = 63, ["F6"] = 64, ["F7"] = 65, ["F8"] = 66, ["F9"] = 67, ["F10"] = 68,
        ["NumLock"] = 69,
        ["ScrollLock"] = 70, ["Scroll"] = 70,
        ["Numpad7"] = 71, ["NumPad7"] = 71,
        ["Numpad8"] = 72, ["NumPad8"] = 72,
        ["Numpad9"] = 73, ["NumPad9"] = 73,
        ["NumpadSubtract"] = 74, ["Subtract"] = 74,
        ["Numpad4"] = 75, ["NumPad4"] = 75,
        ["Numpad5"] = 76, ["NumPad5"] = 76,
        ["Numpad6"] = 77, ["NumPad6"] = 77,
        ["NumpadAdd"] = 78, ["Add"] = 78,
        ["Numpad1"] = 79, ["NumPad1"] = 79,
        ["Numpad2"] = 80, ["NumPad2"] = 80,
        ["Numpad3"] = 81, ["NumPad3"] = 81,
        ["Numpad0"] = 82, ["NumPad0"] = 82,
        ["NumpadDecimal"] = 83, ["Decimal"] = 83,
        ["IntlBackslash"] = 86, ["Oem102"] = 86,
        ["F11"] = 87, ["F12"] = 88,
        ["IntlRo"] = 89, ["AbntC1"] = 89,
        ["NumpadEnter"] = 96,
        ["ControlRight"] = 97, ["RightCtrl"] = 97,
        ["NumpadDivide"] = 98, ["Divide"] = 98,
        ["PrintScreen"] = 99, ["Snapshot"] = 99,
        ["AltRight"] = 100, ["RightAlt"] = 100,
        ["Home"] = 102,
        ["ArrowUp"] = 103, ["Up"] = 103,
        ["PageUp"] = 104,
        ["ArrowLeft"] = 105, ["Left"] = 105,
        ["ArrowRight"] = 106, ["Right"] = 106,
        ["End"] = 107,
        ["ArrowDown"] = 108, ["Down"] = 108,
        ["PageDown"] = 109, ["Next"] = 109,
        ["Insert"] = 110,
        ["Delete"] = 111,
        ["NumpadComma"] = 121, ["AbntC2"] = 121,
        ["IntlYen"] = 124,
        ["MetaLeft"] = 125, ["LWin"] = 125,
        ["MetaRight"] = 126, ["RWin"] = 126,
    };

    public static uint MapKeyToEvdev(string physical, string logical)
    {
        if (!string.IsNullOrEmpty(physical) && s_evdevKeyMap.TryGetValue(physical, out uint code))
            return code;
        if (!string.IsNullOrEmpty(logical) && s_evdevKeyMap.TryGetValue(logical, out code))
            return code;
        return 0;
    }

    public static (int Width, int Height) ComputeRenderSurfaceSize(
        double boundsWidth,
        double boundsHeight,
        double renderScaling,
        bool stretchToFill,
        double renderResolutionScale)
    {
        double scale = renderResolutionScale < 0.999 ? renderResolutionScale : renderScaling;
        double rw = boundsWidth * scale;
        double rh = boundsHeight * scale;
        if (stretchToFill && rw > 2 && rh > 2)
        {
            if (rw / rh > NativeGameAspect)
            {
                int h = Math.Max(2, (int)Math.Round(rh));
                int w = Math.Max(2, (int)Math.Round(rh * NativeGameAspect));
                return (w, h);
            }
            else
            {
                int w = Math.Max(2, (int)Math.Round(rw));
                int h = Math.Max(2, (int)Math.Round(rw / NativeGameAspect));
                return (w, h);
            }
        }

        return (Math.Max(1, (int)Math.Round(rw)), Math.Max(1, (int)Math.Round(rh)));
    }

    public static (double X, double Y) MapPointerPosition(
        double localX,
        double localY,
        double boundsWidth,
        double boundsHeight,
        double renderScaling,
        bool stretchToFill,
        double renderResolutionScale,
        int surfaceWidth,
        int surfaceHeight)
    {
        if ((stretchToFill || renderResolutionScale < 0.999)
            && surfaceWidth > 0 && surfaceHeight > 0
            && boundsWidth > 0 && boundsHeight > 0)
        {
            return (localX / boundsWidth * surfaceWidth, localY / boundsHeight * surfaceHeight);
        }
        return (localX * renderScaling, localY * renderScaling);
    }
}
