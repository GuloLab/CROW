using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Pilote <Crow.exe> <scénario.txt> [dossier d'essai] : joue un scénario, une commande par ligne (README.md). Code 0 si tout est bon.
Console.OutputEncoding = System.Text.Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string exe = Path.GetFullPath(args[0]);
string[] script = File.ReadAllLines(args[1]);
string folder = Path.GetFullPath(args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), $"crow-pilote-{Environment.ProcessId}"));
Directory.CreateDirectory(folder);
Environment.SetEnvironmentVariable("CROW_ESSAI", folder); // sans elle, CROW se servirait des réglages de l'utilisateur
Environment.SetEnvironmentVariable("CROW_ESSAI_NOM", Environment.ProcessId.ToString());
nint desktop = Native.CreateDesktop($"CrowEssai{Environment.ProcessId}", 0, 0, 0, 0x01FF, 0);
if (desktop == 0) throw new System.ComponentModel.Win32Exception();
int bad = 1;
var thread = new Thread(() => { if (!Native.SetThreadDesktop(desktop)) throw new System.ComponentModel.Win32Exception(); bad = new Play(exe, folder).Run(script); });
thread.SetApartmentState(ApartmentState.MTA);
thread.Start();
thread.Join();
Native.CloseDesktop(desktop);
if (args.Length <= 2) try { foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(folder, true); } catch (IOException) { }
return bad;

sealed class Play(string exe, string folder)
{
    readonly nint layout = Native.LoadKeyboardLayout("0000040C", 0x80); // clavier français, sans l'activer
    Process? crow;
    nint window;
    int bad;

    public int Run(string[] script)
    {
        try
        {
            foreach (string raw in script)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') { if (line.Length > 0) Console.WriteLine(line); continue; }
                int space = line.IndexOf(' ');
                string what = space < 0 ? line : line[..space], rest = space < 0 ? "" : line[(space + 1)..].Trim();
                try { Do(what, rest); }
                catch (Exception e) when (e is not NotSupportedException) { Fail($"{line} : {e.GetType().Name} {e.Message}"); }
                if (crow is { HasExited: true } && what is not ("fini" or "panne" or "lancer" or "dormir")) { Fail($"CROW s'est arrêté (code {crow.ExitCode:X}) pendant : {line}"); break; }
            }
        }
        finally { if (crow is { HasExited: false }) { crow.Kill(); crow.WaitForExit(); } }
        Console.WriteLine(bad == 0 ? "TOUT EST BON" : $"{bad} échec(s)");
        return bad;
    }

    void Fail(string what) { bad++; Console.WriteLine("ÉCHEC " + what); }
    void Check(string what, bool good) { if (good) Console.WriteLine("  ok  " + what); else Fail(what); }

    void Do(string what, string rest)
    {
        switch (what)
        {
            case "lancer": // première fois : CROW ; ensuite : une autre instance, qui lui passe son ordre
                var start = new Native.Startup { Size = Marshal.SizeOf<Native.Startup>(), Desktop = $"CrowEssai{Environment.ProcessId}" };
                if (!Native.CreateProcess(exe, $"\"{exe}\" {rest.Replace("{essai}", folder)}", 0, 0, false, 0, 0, null, ref start, out var info)) throw new System.ComponentModel.Win32Exception();
                var started = Process.GetProcessById(info.Id);
                _ = started.SafeHandle; // gardé ouvert : sans lui, le code de sortie serait perdu
                if (crow is null) crow = started; else started.WaitForExit(10_000);
                break;
            case "dormir": Thread.Sleep(int.Parse(rest)); break;
            case "fenetres": foreach (nint w in Windows()) { Native.GetWindowRect(w, out var r); Console.WriteLine($"      « {Title(w)} » {r.Left},{r.Top} {r.Right - r.Left}×{r.Bottom - r.Top}"); } break;
            case "fenetre": Take(rest); break;
            case "retiree": Check($"fenêtre « {rest} » retirée de l'écran", Until(() => Windows().Where(w => Title(w) == rest).All(w => Native.DwmGetWindowAttribute(w, 14, out int cloaked, 4) == 0 && (cloaked & 1) != 0))); break;
            case "absente": Check($"plus de fenêtre « {rest} »", Until(() => !Windows().Any(w => Title(w).Contains(rest)))); break;
            case "arbre": Print(Root(), 0); break;
            case "touche": Press(rest); break;
            case "tenir": case "lacher": { var state = new byte[256]; if (what == "tenir") state[Names[rest]] = 0x80; Native.SetKeyboardState(state); Send(Names[rest], what == "tenir" ? 0x100u : 0x101u); Thread.Sleep(40); break; } // ctrl, maj : pendant un clic ou un glissement
            case "texte": foreach (char c in rest) { short k = Native.VkKeyScanEx(c, layout); var held = new List<int>(); if ((k >> 8 & 1) != 0) held.Add(0x10); if ((k >> 8 & 6) == 6) held.Add(0xA5); Press(k & 0xFF, [.. held]); } break;
            case "clic": { var p = At(rest); Mouse(0x200, 0, p); Mouse(0x201, 1, p); Mouse(0x202, 0, p); Thread.Sleep(120); break; }
            case "clic-droit": { var p = At(rest); Mouse(0x200, 0, p); Mouse(0x204, 2, p); Mouse(0x205, 0, p); Thread.Sleep(120); break; }
            case "clic-milieu": { var p = At(rest); Mouse(0x200, 0, p); Mouse(0x207, 0x10, p); Mouse(0x208, 0, p); Thread.Sleep(120); break; }
            case "double-clic": { var p = At(rest); Mouse(0x200, 0, p); for (int i = 0; i < 2; i++) { Mouse(0x201, 1, p); Mouse(0x202, 0, p); } Thread.Sleep(120); break; }
            case "survol": Mouse(0x200, 0, At(rest)); Thread.Sleep(60); break;
            case "glisser": case "glisser-milieu": // x1 y1 x2 y2
                var (down, on, up) = what == "glisser" ? (0x201u, 1, 0x202u) : (0x207u, 0x10, 0x208u);
                var v = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                var from = new Native.Point(); Native.ClientToScreen(window, ref from); // la fenêtre peut suivre la souris
                (int, int) Now(int x, int y) { var q = new Native.Point { X = from.X + x, Y = from.Y + y }; Native.ScreenToClient(window, ref q); return (q.X, q.Y); }
                Mouse(0x200, 0, (v[0], v[1])); Mouse(down, on, (v[0], v[1]));
                for (int i = 1; i <= 8; i++) { Thread.Sleep(15); Mouse(0x200, on, Now(v[0] + (v[2] - v[0]) * i / 8, v[1] + (v[3] - v[1]) * i / 8)); }
                Thread.Sleep(30); Mouse(up, 0, Now(v[2], v[3])); Thread.Sleep(120); break;
            case "molette": { var m = rest.Split(' ').Select(int.Parse).ToArray(); var q = new Native.Point { X = m[0], Y = m[1] }; Mouse(0x200, 0, (m[0], m[1])); Native.ClientToScreen(window, ref q); Native.PostMessage(window, 0x20A, (nint)(m[2] * 120 << 16), Pack((q.X, q.Y))); Thread.Sleep(120); break; } // x y crans
            case "bouton": Act(Find(rest)); Wake(); Thread.Sleep(200); break;
            case "viser": Find(rest, true).SetFocus(); Wake(); Thread.Sleep(80); break;
            case "ecrire": { int i = rest.IndexOf('='); ((ValuePattern)Find(rest[..i].Trim()).GetCurrentPattern(ValuePattern.Pattern)).SetValue(rest[(i + 1)..].Trim()); Thread.Sleep(120); break; } // nom = valeur
            case "voir": Check($"« {rest} » est lu", Until(() => All().Any(e => e.Current.Name.Contains(rest) || (Value(e)?.Contains(rest) ?? false) || e.Current.HelpText.Contains(rest)) || Help().Contains(rest))); break;
            case "pas-voir": Check($"« {rest} » n'est pas lu", !All().Any(e => e.Current.Name.Contains(rest))); break;
            case "vaut": { int i = rest.IndexOf('='); string? got = Value(Find(rest[..i].Trim(), true)); Check($"{rest}{(got == rest[(i + 1)..].Trim() ? "" : $", lu : {got}")}", got == rest[(i + 1)..].Trim()); break; }
            case "clavier": { string got = ""; Until(() => (got = Say(Focused())).Contains(rest), 2000); Check($"clavier sur « {rest} »{(got.Contains(rest) ? "" : $", lu : {got}")}", got.Contains(rest)); break; }
            case "tabulation": { var seen = new List<string>(); for (int i = 0; i < 80; i++) { Press(0x09); Thread.Sleep(60); Until(() => Focused() is not null, 800); string now = Say(Focused()); if (seen.Count > 0 && now == seen[0]) break; seen.Add(now); } Console.WriteLine($"      {seen.Count} arrêts : {string.Join(" → ", seen)}"); Check("aucun arrêt sans nom", !seen.Any(s => s == "rien" || s.Contains("«  »"))); break; }
            case "image": Shoot(rest.Replace("{essai}", folder)); break;
            case "fichier": { string path = rest.Replace("{essai}", folder); Check($"fichier {rest}", Until(() => Directory.Exists(Path.GetDirectoryName(path)) && Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)).Any(f => new FileInfo(f).Length > 0))); break; } // * accepté
            case "pas-fichier": { string path = rest.Replace("{essai}", folder); Check($"pas de fichier {rest}", !Directory.Exists(Path.GetDirectoryName(path)) || Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)).Length == 0); break; }
            case "copier": { var n = rest.Replace("{essai}", folder).Split('|', StringSplitOptions.TrimEntries); Directory.CreateDirectory(Path.GetDirectoryName(n[1])!); File.Copy(n[0], n[1], true); break; } // de | vers
            case "contient": { int i = rest.IndexOf('='); string path = rest[..i].Trim().Replace("{essai}", folder), want = rest[(i + 1)..].Trim(); Check($"{rest}", Until(() => File.Exists(path) && File.ReadAllText(path).Contains(want), 4000)); break; } // fichier = texte
            case "reglage": { int i = rest.IndexOf('='); string want = rest[(i + 1)..].Trim(); string? got = null; bool good = Until(() => (got = Setting(rest[..i].Trim())) == want, 4000); Check($"réglage {rest}{(good ? "" : $", lu : {got}")}", good); break; } // Champ.Champ = valeur
            case "raccourci": { nint ears = Native.FindWindowEx(-3, 0, null, $"CROW Rust raccourcis.Essai{Environment.ProcessId}"); Check($"raccourci {rest}", ears != 0 && Native.PostMessage(ears, Native.RegisterWindowMessage("CROW.Relay"), int.Parse(rest), 0)); Thread.Sleep(400); break; } // Impr. écran avec ces modificateurs (1 Alt, 2 Ctrl, 4 Maj), par la voie du relais administrateur
            case "memoire": crow!.Refresh(); Console.WriteLine($"      {crow.PrivateMemorySize64 >> 20} Mo privés, {crow.WorkingSet64 >> 20} Mo en tout"); break;
            case "taille": { var t = rest.Split(' ').Select(int.Parse).ToArray(); Native.GetWindowRect(window, out var o); Native.GetClientRect(window, out var c); Native.SetWindowPos(window, 0, 0, 0, t[0] + o.Right - o.Left - c.Right, t[1] + o.Bottom - o.Top - c.Bottom, 0x16); Thread.Sleep(300); break; } // largeur hauteur du contenu
            case "fermer": Native.PostMessage(window, 0x10, 0, 0); Thread.Sleep(200); break;
            case "fin-session": // Windows se ferme : chaque fenêtre est prévenue, puis le programme est arrêté
                foreach (ProcessThread t in crow!.Threads) Native.EnumThreadWindows(t.Id, (h, _) => { Native.SendMessage(h, 0x11, 0, 0); Native.SendMessage(h, 0x16, 1, 0); return true; }, 0);
                crow.Kill(); crow.WaitForExit(); crow = null; window = 0; break;
            case "tuer": crow!.Kill(); crow.WaitForExit(); crow = null; window = 0; break; // comme une panne : rien n'est prévenu
            case "icone": // de la barre des tâches, qui n'existe pas ici : ce qu'elle dirait à sa fenêtre, sans taille
                foreach (ProcessThread t in crow!.Threads) Native.EnumThreadWindows(t.Id, (h, _) => { Native.GetWindowRect(h, out var r); if (Title(h) == "CROW" && r.Right == r.Left) Native.PostMessage(h, 0x8001, 0, rest == "menu" ? 0x7B : 0x400); return true; }, 0);
                Thread.Sleep(300); break;
            case "verrouiller": // la fenêtre qui l'apprend n'est pas dans la liste des autres
                foreach (ProcessThread t in crow!.Threads) for (nint h = 0; (h = Native.FindWindowEx(-3, h, 0, 0)) != 0;) if (Native.GetWindowThreadProcessId(h, 0) == t.Id) Native.SendMessage(h, 0x2B1, 7, 0);
                break;
            case "panne": Native.PostMessage(window, 0x10, 0, 0); crow!.WaitForExit(10_000); Check("CROW s'est fermé sur une erreur imprévue", crow is { HasExited: true, ExitCode: 1 }); crow = null; window = 0; break; // son message est la fenêtre en cours
            case "fini": Check("CROW s'est arrêté de lui-même", crow!.WaitForExit(rest.Length > 0 ? int.Parse(rest) : 10_000)); Check($"code {crow.ExitCode}", crow.ExitCode == 0); break;
            case "journal": foreach (string f in Directory.GetFiles(folder, "crow.log", SearchOption.AllDirectories)) foreach (string l in File.ReadAllLines(f)) Console.WriteLine("      " + l); break;
            default: throw new NotSupportedException($"commande inconnue : {what}");
        }
    }

    // --- Fenêtres

    List<nint> Windows()
    {
        var all = new List<nint>();
        crow!.Refresh();
        foreach (ProcessThread t in crow.Threads) Native.EnumThreadWindows(t.Id, (h, _) => { if (Native.IsWindowVisible(h)) all.Add(h); return true; }, 0);
        return all;
    }
    static string Title(nint w) { var b = new char[256]; return new(b, 0, Native.GetWindowText(w, b, 256)); }
    static bool Until(Func<bool> good, int most = 8000) { for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < most; Thread.Sleep(40)) { try { if (good()) return true; } catch (ElementNotAvailableException) { } } return false; }

    /// Attend une fenêtre dont le titre contient ce texte et lui donne le clavier.
    string? Setting(string path)
    {
        try
        {
            System.Text.Json.Nodes.JsonNode? node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "settings.json")));
            foreach (string part in path.Split('.')) node = node is System.Text.Json.Nodes.JsonArray list ? list.ElementAtOrDefault(int.Parse(part)) : node?[part];
            return node?.ToString() ?? "null";
        }
        catch (IOException) { return null; } // en cours d'écriture
    }

    void Take(string title)
    {
        nint found = 0;
        int bar = title.IndexOf('|'), rank = bar < 0 ? 0 : int.Parse(title[(bar + 1)..]); // « titre | 1 » : la deuxième de ce nom, de la plus haute à la plus basse
        if (bar >= 0) title = title[..bar].Trim();
        bool there = Until(() => (found = Windows().Where(w => Title(w).Contains(title)).ElementAtOrDefault(rank)) != 0);
        Check($"fenêtre « {title} »", there);
        if (!there) { window = 0; throw new InvalidOperationException("fenêtres : " + string.Join(", ", Windows().Select(Title))); }
        if (window != 0 && window != found) Native.SendMessage(window, 0x08, 0, 0);
        window = found;
        Native.AttachThreadInput(Native.GetCurrentThreadId(), Native.GetWindowThreadProcessId(window, 0), true);
        Native.SetForegroundWindow(window);
        Wake();
        Thread.Sleep(350);
    }

    /// <summary>Sur un bureau invisible, Windows ne dit jamais à une fenêtre qu'elle est au premier plan.</summary>
    void Wake()
    {
        var calm = new Native.Flash { Size = Marshal.SizeOf<Native.Flash>(), Window = window };
        Native.FlashWindowEx(ref calm); // le premier plan refusé fait clignoter la fenêtre, qui perdrait le clavier une demi-seconde sur deux
        Native.SetFocus(window);
        Native.SendMessage(window, 0x86, 1, 0);
        Native.SendMessage(window, 0x07, 0, 0);
    }

    // --- Ce que lit un lecteur d'écran

    AutomationElement Root() => AutomationElement.FromHandle(window);
    IEnumerable<AutomationElement> All() => Root().FindAll(TreeScope.Subtree, Condition.TrueCondition).Cast<AutomationElement>();
    AutomationElement Find(string name, bool focusable = false)
    {
        AutomationElement? found = null;
        Until(() => (found = All().FirstOrDefault(e => e.Current.Name == name && (!focusable || e.Current.IsKeyboardFocusable)) ?? All().FirstOrDefault(e => e.Current.Name.Contains(name) && (!focusable || e.Current.IsKeyboardFocusable))) is not null, 3000);
        return found ?? throw new InvalidOperationException($"« {name} » introuvable");
    }
    static void Act(AutomationElement e)
    {
        if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var i)) ((InvokePattern)i).Invoke();
        else if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var t)) ((TogglePattern)t).Toggle();
        else if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var s)) ((SelectionItemPattern)s).Select();
        else if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var x)) ((ExpandCollapsePattern)x).Expand();
        else throw new InvalidOperationException("ne s'actionne pas");
    }
    AutomationElement? Focused() { var on = new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true); var e = Root().FindFirst(TreeScope.Descendants, on); while (e?.FindFirst(TreeScope.Children, on) is { } c) e = c; return e; }
    static string Say(AutomationElement? e) => e is null ? "rien" : $"{e.Current.ControlType.ProgrammaticName["ControlType.".Length..]} « {e.Current.Name} »";
    static string? Value(AutomationElement e) => e.TryGetCurrentPattern(ValuePattern.Pattern, out var v) ? ((ValuePattern)v).Current.Value : e.TryGetCurrentPattern(RangeValuePattern.Pattern, out var r) ? ((RangeValuePattern)r).Current.Value.ToString() : e.TryGetCurrentPattern(TogglePattern.Pattern, out var t) ? ((TogglePattern)t).Current.ToggleState.ToString() : e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var s) ? ((SelectionItemPattern)s).Current.IsSelected.ToString() : null;
    /// Mode d'emploi d'une fenêtre que CROW dessine lui-même : il passe par l'ancienne voie des lecteurs d'écran.
    string Help() { Guid kind = typeof(Accessibility.IAccessible).GUID; return Native.AccessibleObjectFromWindow(window, 0xFFFFFFFC, ref kind, out var a) == 0 ? a.accHelp[0] ?? "" : ""; }
    static void Print(AutomationElement e, int deep)
    {
        var b = e.Current.BoundingRectangle;
        Console.WriteLine($"{new string(' ', 6 + deep * 2)}{Say(e)}{(Value(e) is { } v ? $" = {v}" : "")}{(e.Current.IsKeyboardFocusable ? " [clavier]" : "")}{(e.Current.IsEnabled ? "" : " [éteint]")}{(e.Current.HelpText is { Length: > 0 } h ? $" ({h})" : "")}{(b.IsEmpty ? "" : $" {b.X:0},{b.Y:0} {b.Width:0}×{b.Height:0}")}");
        foreach (AutomationElement c in e.FindAll(TreeScope.Children, Condition.TrueCondition)) Print(c, deep + 1);
    }

    // --- Clavier et souris : des messages à la fenêtre, jamais les vrais

    static readonly Dictionary<string, int> Names = new(StringComparer.OrdinalIgnoreCase)
    { ["ctrl"] = 0x11, ["maj"] = 0x10, ["alt"] = 0x12, ["entree"] = 0x0D, ["echap"] = 0x1B, ["espace"] = 0x20, ["tab"] = 0x09, ["retour"] = 0x08, ["suppr"] = 0x2E, ["gauche"] = 0x25, ["haut"] = 0x26, ["droite"] = 0x27, ["bas"] = 0x28, ["debut"] = 0x24, ["fin"] = 0x23, ["page-haut"] = 0x21, ["page-bas"] = 0x22, ["inser"] = 0x2D };
    void Press(string keys)
    {
        foreach (string one in keys.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var all = one.Split('+').Select(k => Names.TryGetValue(k, out int c) ? c : k.Length > 1 && k[0] is 'f' or 'F' && int.TryParse(k[1..], out int f) ? 0x6F + f : k.Length == 1 && char.IsAsciiLetterOrDigit(k[0]) ? char.ToUpperInvariant(k[0]) : Native.VkKeyScanEx(k[0], layout) & 0xFF).ToArray();
            Press(all[^1], all[..^1]);
        }
    }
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
        uint at = 1 | (scan & 0xFF) << 16 | ((scan & 0xE000) != 0 || key is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0xA5 ? 1u << 24 : 0) | (message == 0x101 ? 3u << 30 : 0);
        Native.PostMessage(window, message, key switch { 0xA5 => 0x12, _ => key }, unchecked((nint)at));
    }

    /// « x y » dans la fenêtre, en pixels, ou le nom d'un élément : son milieu.
    (int X, int Y) At(string where)
    {
        var v = where.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (v.Length == 2 && int.TryParse(v[0], out int x) && int.TryParse(v[1], out int y)) return (x, y);
        var b = Find(where).Current.BoundingRectangle;
        var p = new Native.Point { X = (int)(b.X + b.Width / 2), Y = (int)(b.Y + b.Height / 2) };
        Native.ScreenToClient(window, ref p);
        return (p.X, p.Y);
    }
    static nint Pack((int X, int Y) p) => unchecked(p.Y << 16 | p.X & 0xFFFF);
    void Mouse(uint message, int held, (int X, int Y) p) => Native.PostMessage(window, message, held, Pack(p));

    /// Ce que la fenêtre dessine, même si aucun écran ne la montre.
    void Shoot(string path)
    {
        Native.GetClientRect(window, out var r);
        nint screen = Native.GetDC(0), dc = Native.CreateCompatibleDC(screen), bitmap = Native.CreateCompatibleBitmap(screen, r.Right, r.Bottom), old = Native.SelectObject(dc, bitmap);
        bool done = Native.PrintWindow(window, dc, 3); // contenu seul, tel qu'il est composé
        Native.SelectObject(dc, old);
        var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        Native.DeleteObject(bitmap); Native.DeleteDC(dc); Native.ReleaseDC(0, screen);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0)) } };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = File.Create(path);
        png.Save(file);
        Check($"image {path}, {r.Right}×{r.Bottom}", done);
    }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct Startup { public int Size; public string? Reserved, Desktop, Title; public int X, Y, W, H, CharsX, CharsY, Fill, Flags; public short Show, Extra; public nint More, In, Out, Error; }
    [StructLayout(LayoutKind.Sequential)] public struct Started { public nint Process, Thread; public int Id, ThreadId; }
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    public delegate bool Each(nint window, nint _);

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint CreateDesktop(string name, nint device, nint mode, int flags, uint access, nint security);
    [DllImport("user32", SetLastError = true)] public static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32")] public static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CreateProcess(string app, string line, nint a, nint b, bool inherit, uint flags, nint environment, string? folder, ref Startup start, out Started info);
    [DllImport("user32")] public static extern bool EnumThreadWindows(int thread, Each each, nint _);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetWindowText(nint window, char[] text, int length);
    [DllImport("user32")] public static extern bool GetWindowRect(nint window, out Rect r);
    [DllImport("user32")] public static extern bool GetClientRect(nint window, out Rect r);
    [DllImport("user32")] public static extern bool ClientToScreen(nint window, ref Point p);
    [DllImport("user32")] public static extern bool ScreenToClient(nint window, ref Point p);
    [DllImport("user32", EntryPoint = "FindWindowExW")] public static extern nint FindWindowEx(nint parent, nint after, nint kind, nint title);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint window, nint _);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("user32")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] public static extern nint SendMessage(nint window, uint message, nint w, nint l);
    [DllImport("user32")] public static extern nint SetFocus(nint window);
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint window, int what, out int value, int size);
    public struct Flash { public int Size; public nint Window; public uint Flags, Count, Time; }
    [DllImport("user32")] public static extern bool FlashWindowEx(ref Flash flash);
    [DllImport("user32")] public static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32")] public static extern bool PostMessage(nint window, uint message, nint w, nint l);
    [DllImport("user32")] public static extern uint MapVirtualKeyEx(uint code, uint kind, nint layout);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern short VkKeyScanEx(char c, nint layout);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint LoadKeyboardLayout(string id, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint FindWindowEx(nint parent, nint after, string? kind, string title);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32")] public static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] public static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("oleacc")] public static extern int AccessibleObjectFromWindow(nint window, uint what, ref Guid kind, out Accessibility.IAccessible found);
    [DllImport("user32")] public static extern nint GetDC(nint window);
    [DllImport("user32")] public static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] public static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32")] public static extern nint SelectObject(nint dc, nint what);
    [DllImport("gdi32")] public static extern bool DeleteObject(nint what);
    [DllImport("gdi32")] public static extern bool DeleteDC(nint dc);
}
