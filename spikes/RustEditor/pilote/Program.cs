using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;

// Pilote <programme> <mesure | parcours> [arguments du programme] : tout se passe sur un bureau Windows invisible. Rien n'est affiché, ni tapé, sur celui de l'utilisateur.
Console.OutputEncoding = System.Text.Encoding.UTF8;
string exe = args[0], what = args[1];
nint desktop = Native.CreateDesktop("CrowEssai", 0, 0, 0, 0x01FF, 0);
if (desktop == 0) throw new System.ComponentModel.Win32Exception();
int code = 0;
var thread = new Thread(() =>
{
    if (!Native.SetThreadDesktop(desktop)) throw new System.ComponentModel.Win32Exception();
    var start = new Native.Startup { Size = Marshal.SizeOf<Native.Startup>(), Desktop = "CrowEssai" };
    if (!Native.CreateProcess(exe, $"\"{exe}\" {string.Join(' ', args[2..])}", 0, 0, false, 0, 0, null, ref start, out var info)) throw new System.ComponentModel.Win32Exception();
    using var process = Process.GetProcessById(info.Id);
    try
    {
        if (what == "mesure") { if (!process.WaitForExit(120_000)) { Console.WriteLine("ÉCHEC : trop long"); code = 1; } }
        else code = new Tour(process).Run();
    }
    catch (Exception e) { Console.WriteLine($"ÉCHEC : {e}"); code = 1; }
    finally { if (!process.HasExited) process.Kill(); }
});
thread.SetApartmentState(ApartmentState.MTA);
thread.Start();
thread.Join();
Native.CloseDesktop(desktop);
return code;

sealed class Tour
{
    readonly nint window;
    readonly uint to;
    readonly AutomationElement root;
    readonly nint layout = Native.LoadKeyboardLayout("0000040C", 0x80); // clavier français, sans l'activer
    int bad;

    public Tour(Process process)
    {
        nint found = 0;
        for (int i = 0; found == 0 && i < 100; i++)
        {
            Thread.Sleep(100);
            Native.EnumThreadWindowsOf(process, h => { if (Native.IsWindowVisible(h) && Native.GetWindowTextLength(h) > 0) found = h; });
        }
        window = found;
        if (window == 0) throw new InvalidOperationException("fenêtre introuvable");
        to = Native.GetWindowThreadProcessId(window, 0);
        if (!Native.AttachThreadInput(Native.GetCurrentThreadId(), to, true)) Console.WriteLine("clavier non partagé");
        Native.SetForegroundWindow(window);
        Native.SetFocus(window);
        Native.SendMessage(window, 0x86, 1, 0); // sur un bureau invisible, Windows ne dit jamais à une fenêtre qu'elle est au premier plan
        Native.SendMessage(window, 0x07, 0, 0);
        Thread.Sleep(700);
        root = AutomationElement.FromHandle(window);
    }

    void Check(string what, bool good, string? got = null) { Console.WriteLine($"{(good ? "  ok  " : "ÉCHEC ")} {what}{(got is null ? "" : $" : {got}")}"); if (!good) bad++; }

    void Press(int key, params int[] held)
    {
        var state = new byte[256];
        foreach (int k in held) state[k] = 0x80;
        if (held.Contains(0xA5)) state[0x11] = state[0xA2] = state[0x12] = 0x80; // AltGr
        foreach (int k in held) Send(k, 0x100);
        Native.SetKeyboardState(state);
        Send(key, 0x100);
        Thread.Sleep(25);
        Send(key, 0x101);
        foreach (int k in held) Send(k, 0x101);
        Thread.Sleep(15);
        Native.SetKeyboardState(new byte[256]);
        Thread.Sleep(25);
    }

    void Send(int key, uint message)
    {
        uint scan = Native.MapVirtualKeyEx((uint)key, 4, layout);
        uint at = 1 | (scan & 0xFF) << 16 | ((scan & 0xE000) != 0 || key is >= 0x21 and <= 0x28 or 0x2E or 0xA5 ? 1u << 24 : 0) | (message == 0x101 ? 3u << 30 : 0);
        Native.PostMessage(window, message, key switch { 0xA5 => 0x12, 0xA0 or 0xA1 => 0x10, 0xA2 or 0xA3 => 0x11, _ => key }, unchecked((nint)at));
    }

    AutomationElement? Focused() => root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true)) is { } inner ? Deep(inner) : null;
    static AutomationElement Deep(AutomationElement e) { while (e.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true)) is { } c) e = c; return e; }
    static string Say(AutomationElement? e) => e is null ? "rien" : $"{e.Current.ControlType.ProgrammaticName["ControlType.".Length..]} « {e.Current.Name} »";
    static string? Value(AutomationElement? e) => e is null ? null : e.TryGetCurrentPattern(ValuePattern.Pattern, out var v) ? ((ValuePattern)v).Current.Value : e.TryGetCurrentPattern(RangeValuePattern.Pattern, out var r) ? ((RangeValuePattern)r).Current.Value.ToString() : null;
    AutomationElement? Named(string name) => root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
    bool Reach(string name) { for (int i = 0; i < 40; i++) { if (Focused()?.Current.Name == name) return true; Press(0x09); } return false; }
    string Live() => string.Join(" | ", root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>().Select(e => e.Current.Name));

    public int Run()
    {
        Console.WriteLine("-- Ce que voit le lecteur d'écran");
        Print(root, 0);
        Console.WriteLine("-- Tabulation");
        var seen = new List<string>();
        for (int i = 0; i < 30; i++)
        {
            Press(0x09);
            string now = Say(Focused());
            if (seen.Count > 0 && now == seen[0]) break;
            seen.Add(now);
        }
        Console.WriteLine("   " + string.Join(" → ", seen));
        Check("douze arrêts, chacun une fois", seen.Count == 12 && seen.Distinct().Count() == 12 && !seen.Contains("rien"), $"{seen.Count}");
        Press(0x09, 0x10);
        Check("Maj+Tab revient en arrière", Say(Focused()) == seen[^1], Say(Focused()));

        Console.WriteLine("-- Commandes");
        Check("aller à Couleur", Reach("Couleur"));
        Press(0x28);
        Check("liste : flèche sans ouvrir", Value(Named("Couleur")) == "Ambre", Value(Named("Couleur")));
        Press(0x0D); Thread.Sleep(150);
        Check("liste ouverte : l'élément lu", Focused() is { } f && f.Current.ControlType == ControlType.ListItem && f.Current.Name == "Ambre", Say(Focused()));
        Press(0x28); Press(0x0D); Thread.Sleep(150);
        Check("liste refermée : valeur et focus", Value(Named("Couleur")) == "Encre" && Focused()?.Current.Name == "Couleur", $"{Value(Named("Couleur"))}, {Say(Focused())}");
        Check("aller à Épingler", Reach("Épingler"));
        Press(0x20);
        Check("bouton à bascule : état lu", Named("Épingler")!.TryGetCurrentPattern(TogglePattern.Pattern, out var t) && ((TogglePattern)t).Current.ToggleState == ToggleState.On);
        Check("aller à Opacité", Reach("Opacité"));
        Press(0x25);
        Check("curseur : valeur lue", Value(Focused()) == "95", Value(Focused()));
        Check("aller aux outils", Reach("Choisir"));
        Press(0x28);
        Check("outil suivant : nom et état lus", Focused()?.Current.Name == "Flèche" && Chosen(Focused()!), Say(Focused()));

        Console.WriteLine("-- Image");
        Check("aller à l'image", Reach("Image à annoter"));
        Press(0x0D);
        Check("Entrée pose une flèche", Live().Contains("Flèche 4 sur 4, à 300 ; 300"), Live());
        Press(0x27); Press(0x28, 0x11);
        Check("flèches : déplacement annoncé", Live().Contains("à 310 ; 301"), Live());
        Press('Z', 0x11); Press('Z', 0x11);
        Check("Ctrl+Z deux fois", Named("Image à annoter")!.Current.HelpText.Contains("aucune") || Live().Contains("aucune"), $"{Live()} / {Named("Image à annoter")!.Current.HelpText}");
        Press(0x22); Press(0x22); Press(0x22);
        Check("Page suivante : troisième annotation", Live().Contains("Texte 3 sur"), Live());

        Console.WriteLine("-- Texte");
        Press(0x0D); Thread.Sleep(200);
        Check("Entrée reprend le texte", Value(Focused()) == "Étape : vérifier ça", $"{Say(Focused())} = {Value(Focused())}");
        foreach (int k in new[] { '2', '9', '0' }) Press(k); // é ç à
        Press(0xDD); Press('E'); // ^ puis e
        Press(0xDD, 0x10); Press('I'); // ¨ puis i
        Press('E', 0xA5); // €
        Check("é ç à ê ï €", Value(Focused()) == "éçàêï€", Value(Focused()));
        Press(0x25, 0x10); Press(0x25, 0x10);
        string chosen = Focused() is { } n && n.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? string.Concat(((TextPattern)p).GetSelection().Select(r => r.GetText(-1))) : "pas de texte lisible";
        Check("sélection lue", chosen == "ï€", chosen);
        Press(0x23); Press(0x0D); Press('A');
        Check("deux lignes", Value(Focused())?.ReplaceLineEndings("\n") == "éçàêï€\na", Value(Focused())?.ReplaceLineEndings("/"));
        Press('Z', 0x11); Press('Z', 0x11);
        Check("Ctrl+Z dans la saisie", Value(Focused())?.Contains('a') == false, Value(Focused()));
        Press(0x1B); Thread.Sleep(150);
        Check("Échap valide et rend le focus à l'image", Focused()?.Current.Name == "Image à annoter" && Live().Contains("Texte posé"), $"{Say(Focused())} ; {Live()}");
        Console.WriteLine(bad == 0 ? "TOUT EST BON" : $"{bad} échec(s)");
        return bad;
    }

    static bool Chosen(AutomationElement e) => e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var s) ? ((SelectionItemPattern)s).Current.IsSelected : e.TryGetCurrentPattern(TogglePattern.Pattern, out var t) && ((TogglePattern)t).Current.ToggleState == ToggleState.On;

    static void Print(AutomationElement e, int deep)
    {
        Console.WriteLine($"{new string(' ', 3 + deep * 2)}{Say(e)}{(Value(e) is { } v ? $" = {v}" : "")}{(e.Current.IsKeyboardFocusable ? " [clavier]" : "")}{(e.Current.HelpText is { Length: > 0 } h ? $" ({h})" : "")}");
        foreach (AutomationElement c in e.FindAll(TreeScope.Children, Condition.TrueCondition)) Print(c, deep + 1);
    }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct Startup { public int Size; public string? Reserved, Desktop, Title; public int X, Y, W, H, CharsX, CharsY, Fill, Flags; public short Show, Extra; public nint More, In, Out, Error; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Started { public nint Process, Thread; public int Id, ThreadId; }
    public delegate bool Each(nint window, nint _);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint CreateDesktop(string name, nint device, nint mode, int flags, uint access, nint security);
    [DllImport("user32", SetLastError = true)] public static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32")] public static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CreateProcess(string app, string line, nint a, nint b, bool inherit, uint flags, nint environment, string? folder, ref Startup start, out Started info);
    [DllImport("user32")] static extern bool EnumThreadWindows(int thread, Each each, nint _);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(nint window);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint window, nint _);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("user32")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] public static extern nint SendMessage(nint window, uint message, nint w, nint l);
    [DllImport("user32")] public static extern nint SetFocus(nint window);
    [DllImport("user32")] public static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32")] public static extern bool PostMessage(nint window, uint message, nint w, nint l);
    [DllImport("user32")] public static extern uint MapVirtualKeyEx(uint code, uint kind, nint layout);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint LoadKeyboardLayout(string id, uint flags);

    public static void EnumThreadWindowsOf(Process process, Action<nint> each)
    {
        process.Refresh();
        foreach (ProcessThread t in process.Threads) EnumThreadWindows(t.Id, (h, _) => { each(h); return true; }, 0);
    }
}
