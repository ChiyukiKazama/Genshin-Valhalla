using Windows.System;

namespace GenshinValhalla.Helpers;

internal static class VirtualKeyLabel
{
    internal static string FromCode(int code) => code switch
    {
        0 => LocalText.Label("未绑定"),
        1 => "Mouse 1", 2 => "Mouse 2", 4 => "Mouse 3", 5 => "Mouse 4", 6 => "Mouse 5",
        8 => "Backspace", 13 => "Enter", 16 => "Shift", 17 => "Ctrl", 18 => "Alt",
        20 => "Caps Lock", 27 => "Esc", 32 => "Space", 33 => "Page Up", 34 => "Page Down",
        44 => "Print Screen", 91 => "LWin", 92 => "RWin", 93 => "Menu",
        >=48 and <=57 or >=65 and <=90 => ((char)code).ToString(),
        >=96 and <=105 => Numpad((char)('0'+code-96)),
        >=106 and <=111 => Numpad("*+,-./"[code-106]),
        >=112 and <=135 => $"F{code-111}",
        144 => "Num Lock", 145 => "Scroll Lock", 146 => Numpad('='),
        160 => "LShift", 161 => "RShift", 162 => "LCtrl", 163 => "RCtrl", 164 => "LAlt", 165 => "RAlt",

        // Media keys and OEM punctuation are absent from the WinRT enum.
        173 => "Mute", 174 => "Volume Down", 175 => "Volume Up",
        176 => "Next Track", 177 => "Previous Track", 178 => "Media Stop", 179 => "Play/Pause",
        180 => "Mail", 181 => "Media Select", 182 => "Launch App 1", 183 => "Launch App 2",

        // Use the unshifted US keycaps regardless of the active input method.
        0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/", 0xC0 => "`",
        0xDB => "[", 0xDC or 0xE2 => "\\", 0xDD => "]", 0xDE => "'",

        0xE5 => "IME Process", 0xE7 => "Packet", 0xF6 => "Attn", 0xF7 => "CrSel", 0xF8 => "ExSel",
        0xF9 => "Erase EOF", 0xFA => "Play", 0xFB => "Zoom", 0xFD => "PA1", 0xFE => "Clear",
        _ => Enum.GetName((VirtualKey)code) ?? $"Custom（{code}）"
    };

    private static string Numpad(char symbol) => $"{LocalText.Label("小键盘")} {symbol}";
}
