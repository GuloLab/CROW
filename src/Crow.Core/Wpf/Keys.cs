namespace System.Windows.Input
{
/// <summary>Les touches de WPF, avec les mêmes noms, enregistrés dans les réglages, et les mêmes valeurs, qui sont aussi celles d'Avalonia.</summary>
public enum Key
{
    None = 0, Cancel = 1, Back = 2, Tab = 3, LineFeed = 4, Clear = 5, Return = 6, Enter = 6, Pause = 7, Capital = 8, CapsLock = 8, KanaMode = 9, HangulMode = 9,
    JunjaMode = 10, FinalMode = 11, HanjaMode = 12, KanjiMode = 12, Escape = 13, ImeConvert = 14, ImeNonConvert = 15, ImeAccept = 16, ImeModeChange = 17,
    Space = 18, Prior = 19, PageUp = 19, Next = 20, PageDown = 20, End = 21, Home = 22, Left = 23, Up = 24, Right = 25, Down = 26, Select = 27, Print = 28,
    Execute = 29, Snapshot = 30, PrintScreen = 30, Insert = 31, Delete = 32, Help = 33, D0 = 34, D1 = 35, D2 = 36, D3 = 37, D4 = 38, D5 = 39, D6 = 40, D7 = 41,
    D8 = 42, D9 = 43, A = 44, B = 45, C = 46, D = 47, E = 48, F = 49, G = 50, H = 51, I = 52, J = 53, K = 54, L = 55, M = 56, N = 57, O = 58, P = 59, Q = 60,
    R = 61, S = 62, T = 63, U = 64, V = 65, W = 66, X = 67, Y = 68, Z = 69, LWin = 70, RWin = 71, Apps = 72, Sleep = 73, NumPad0 = 74, NumPad1 = 75, NumPad2 = 76,
    NumPad3 = 77, NumPad4 = 78, NumPad5 = 79, NumPad6 = 80, NumPad7 = 81, NumPad8 = 82, NumPad9 = 83, Multiply = 84, Add = 85, Separator = 86, Subtract = 87,
    Decimal = 88, Divide = 89, F1 = 90, F2 = 91, F3 = 92, F4 = 93, F5 = 94, F6 = 95, F7 = 96, F8 = 97, F9 = 98, F10 = 99, F11 = 100, F12 = 101, F13 = 102,
    F14 = 103, F15 = 104, F16 = 105, F17 = 106, F18 = 107, F19 = 108, F20 = 109, F21 = 110, F22 = 111, F23 = 112, F24 = 113, NumLock = 114, Scroll = 115,
    LeftShift = 116, RightShift = 117, LeftCtrl = 118, RightCtrl = 119, LeftAlt = 120, RightAlt = 121, BrowserBack = 122, BrowserForward = 123, BrowserRefresh = 124,
    BrowserStop = 125, BrowserSearch = 126, BrowserFavorites = 127, BrowserHome = 128, VolumeMute = 129, VolumeDown = 130, VolumeUp = 131, MediaNextTrack = 132,
    MediaPreviousTrack = 133, MediaStop = 134, MediaPlayPause = 135, LaunchMail = 136, SelectMedia = 137, LaunchApplication1 = 138, LaunchApplication2 = 139,
    Oem1 = 140, OemSemicolon = 140, OemPlus = 141, OemComma = 142, OemMinus = 143, OemPeriod = 144, Oem2 = 145, OemQuestion = 145, Oem3 = 146, OemTilde = 146,
    AbntC1 = 147, AbntC2 = 148, Oem4 = 149, OemOpenBrackets = 149, Oem5 = 150, OemPipe = 150, Oem6 = 151, OemCloseBrackets = 151, Oem7 = 152, OemQuotes = 152,
    Oem8 = 153, Oem102 = 154, OemBackslash = 154, ImeProcessed = 155, System = 156, OemAttn = 157, DbeAlphanumeric = 157, OemFinish = 158, DbeKatakana = 158,
    OemCopy = 159, DbeHiragana = 159, OemAuto = 160, DbeSbcsChar = 160, OemEnlw = 161, DbeDbcsChar = 161, OemBackTab = 162, DbeRoman = 162, Attn = 163,
    DbeNoRoman = 163, CrSel = 164, DbeEnterWordRegisterMode = 164, ExSel = 165, DbeEnterImeConfigureMode = 165, EraseEof = 166, DbeFlushString = 166, Play = 167,
    DbeCodeInput = 167, Zoom = 168, DbeNoCodeInput = 168, NoName = 169, DbeDetermineString = 169, Pa1 = 170, DbeEnterDialogConversionMode = 170, OemClear = 171,
    DeadCharProcessed = 172,
}

[Flags]
public enum ModifierKeys { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }

/// <summary>Touche d'un code de Windows, pour celles que montrent les vidéos.</summary>
public static class KeyInterop
{
    public static Key KeyFromVirtualKey(int code) => code switch
    {
        8 => Key.Back, 9 => Key.Tab, 13 => Key.Enter, 27 => Key.Escape,
        >= 0x20 and <= 0x28 => Key.Space + (code - 0x20), // espace, pages, fin, début, flèches
        0x2D => Key.Insert, 0x2E => Key.Delete,
        >= '0' and <= '9' => Key.D0 + (code - '0'),
        >= 'A' and <= 'Z' => Key.A + (code - 'A'),
        >= 0x60 and <= 0x6F => Key.NumPad0 + (code - 0x60),
        >= 0x70 and <= 0x87 => Key.F1 + (code - 0x70),
        >= 0xBA and <= 0xC0 => Key.Oem1 + (code - 0xBA),
        >= 0xDB and <= 0xDF => Key.Oem4 + (code - 0xDB),
        0xE2 => Key.Oem102,
        _ => Key.None,
    };
}
}

namespace Windows.Win32.UI.Input.KeyboardAndMouse
{
    /// <summary>Codes des boutons et des touches que lit <see cref="Crow.Record.InputMarks"/>, avec les noms de Windows.</summary>
    public enum VIRTUAL_KEY
    {
        VK_LBUTTON = 1, VK_RBUTTON = 2, VK_MBUTTON = 4, VK_BACK = 8, VK_TAB = 9, VK_RETURN = 13, VK_SHIFT = 16, VK_CONTROL = 17, VK_MENU = 18, VK_ESCAPE = 27,
        VK_SPACE = 32, VK_PRIOR, VK_NEXT, VK_END, VK_HOME, VK_LEFT, VK_UP, VK_RIGHT, VK_DOWN, VK_INSERT = 45, VK_DELETE = 46,
        VK_0 = 48, VK_1, VK_2, VK_3, VK_4, VK_5, VK_6, VK_7, VK_8, VK_9,
        VK_A = 65, VK_B, VK_C, VK_D, VK_E, VK_F, VK_G, VK_H, VK_I, VK_J, VK_K, VK_L, VK_M, VK_N, VK_O, VK_P, VK_Q, VK_R, VK_S, VK_T, VK_U, VK_V, VK_W, VK_X, VK_Y, VK_Z, VK_LWIN, VK_RWIN,
        VK_NUMPAD0 = 96, VK_NUMPAD1, VK_NUMPAD2, VK_NUMPAD3, VK_NUMPAD4, VK_NUMPAD5, VK_NUMPAD6, VK_NUMPAD7, VK_NUMPAD8, VK_NUMPAD9, VK_MULTIPLY, VK_ADD, VK_SEPARATOR, VK_SUBTRACT, VK_DECIMAL, VK_DIVIDE,
        VK_F1, VK_F2, VK_F3, VK_F4, VK_F5, VK_F6, VK_F7, VK_F8, VK_F9, VK_F10, VK_F11, VK_F12, VK_F24 = 135,
        VK_LSHIFT = 160, VK_RSHIFT, VK_LCONTROL, VK_RCONTROL, VK_LMENU, VK_RMENU,
        VK_OEM_1 = 186, VK_OEM_PLUS, VK_OEM_COMMA, VK_OEM_MINUS, VK_OEM_PERIOD, VK_OEM_2, VK_OEM_3, VK_OEM_4 = 219, VK_OEM_5, VK_OEM_6, VK_OEM_7, VK_OEM_8, VK_OEM_102 = 226,
    }
}
