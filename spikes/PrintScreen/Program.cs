// P-01 : CROW peut-il prendre Impr. écran sans redémarrage ? Prototype jetable.
//   auto     frappes simulées, réglage Windows absent, à 1, puis à 0
//   hook     frappes simulées, hook clavier seul, deux séries de 20, réglage inchangé
//   manuel   hook clavier, compte les appuis physiques pendant 10 min au plus (Échap dans la console pour finir)
//   hotkey   comme manuel, avec RegisterHotKey et le réglage à 0 (à lancer après réouverture de session)
//   temoin   à lancer en administrateur : compte les appuis sans les consommer, s'arrête après 5
//   variantes frappes simulées, RegisterHotKey avec et sans MOD_NOREPEAT, réglage inchangé
//   admin    touche reçue devant une fenêtre administrateur ? Réglage à 0 et Explorateur relancé, puis relais élevé ; tout est rétabli à la fin
//   restore  rétablit le réglage d'origine après une interruption brutale
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

const string KeyPath = @"Control Panel\Keyboard", ValueName = "PrintScreenKeyForSnippingEnabled";
const int HotkeyId = 1;
bool dry = Environment.GetCommandLineArgs().Contains("sec"); // répétition à blanc : F13, sans élévation ni changement de réglage
int Vk = dry ? 0x7C : 0x2C;
const uint ModNoRepeat = 0x4000, WmHotkey = 0x0312;
string backup = Path.Combine(Path.GetTempPath(), "crow-p01-backup.txt");

object? Read() { using var k = Registry.CurrentUser.OpenSubKey(KeyPath); return k?.GetValue(ValueName); }
void Apply(object? v)
{
    using var k = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true)!;
    if (v is null) k.DeleteValue(ValueName, throwOnMissingValue: false);
    else k.SetValue(ValueName, Convert.ToInt32(v), RegistryValueKind.DWord);
}
string Show(object? v) => v?.ToString() ?? "absent";
void Restore()
{
    if (!File.Exists(backup)) return;
    string s = File.ReadAllText(backup);
    Apply(s == "absent" ? null : int.Parse(s));
    File.Delete(backup);
    Console.WriteLine($"Réglage rétabli : {Show(Read())}");
}

// Pompe les messages pendant la durée donnée et compte les WM_HOTKEY.
int Pump(int ms)
{
    int n = 0;
    for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < ms; Thread.Sleep(5))
        while (Native.PeekMessage(out var m, 0, 0, 0, 1))
            if (m.message == WmHotkey) n++;
    return n;
}
void Press(byte vk, byte scan, uint ext) { Native.keybd_event(vk, scan, ext, 0); Thread.Sleep(30); Native.keybd_event(vk, scan, ext | 2, 0); }

bool SnippingVisible()
{
    var pids = Process.GetProcesses().Where(p => p.ProcessName is "SnippingTool" or "ScreenClippingHost" or "ScreenSketch").Select(p => (uint)p.Id).ToHashSet();
    bool found = false;
    if (pids.Count > 0)
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (!pids.Contains(pid) || !Native.IsWindowVisible(h)) return true;
            Native.DwmGetWindowAttribute(h, 14, out int cloaked, 4);
            found = cloaked == 0;
            return !found;
        }, 0);
    return found;
}

// Témoin : un raccourci libre, simulé de la même façon, doit être reçu.
void Control()
{
    const byte f11 = 0x7A;
    bool ok = Native.RegisterHotKey(0, 2, ModNoRepeat | 0x0002 | 0x0004, f11);
    int n = 0;
    for (int i = 0; i < 5; i++)
    {
        Native.keybd_event(0x11, 0x1D, 0, 0); Native.keybd_event(0x10, 0x2A, 0, 0);
        Press(f11, 0x57, 0);
        Native.keybd_event(0x10, 0x2A, 2, 0); Native.keybd_event(0x11, 0x1D, 2, 0);
        n += Pump(200);
    }
    Native.UnregisterHotKey(0, 2);
    Console.WriteLine($"| témoin Ctrl+Maj+F11 | {(ok ? "réussi" : "échec")} | {n}/5 | - |");
}

void Scenario(int? value, int presses, bool broadcast = false, bool hook = false)
{
    Apply(value);
    if (broadcast)
    {
        Native.SendMessageTimeout(0xFFFF, 0x001A, 0, @"Control Panel\Keyboard", 2, 1000, out _);
        Pump(2000);
    }
    int hooked = 0;
    Native.HookProc proc = (code, w, l) =>
    {
        if (code < 0 || Marshal.ReadInt32(l) != Vk) return Native.CallNextHookEx(0, code, w, l);
        if (w is 0x100 or 0x104) hooked++;
        return 1; // touche consommée
    };
    nint hh = hook ? Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0) : 0;
    if (hook && hh == 0) Console.WriteLine($"Hook refusé : {Marshal.GetLastWin32Error()}");
    bool ok = !hook && Native.RegisterHotKey(0, HotkeyId, ModNoRepeat, (uint)Vk);
    int err = ok ? 0 : Marshal.GetLastWin32Error(), received = 0, snips = 0;
    Pump(300);
    for (int i = 0; i < 20 && SnippingVisible(); i++) { Press(0x1B, 0x01, 0); Pump(500); }
    for (int i = 0; i < presses; i++)
    {
        Press((byte)Vk, 0x37, 1);
        received += Pump(700);
        if (!SnippingVisible()) continue;
        snips++;
        Press(0x1B, 0x01, 0);
        Pump(700);
    }
    if (ok) Native.UnregisterHotKey(0, HotkeyId);
    if (hh != 0) Native.UnhookWindowsHookEx(hh);
    GC.KeepAlive(proc);
    received += hooked;
    string how = hook ? "hook clavier" : ok ? "réussi" : $"échec {err}";
    Console.WriteLine($"| {Show(value)}{(broadcast ? " + WM_SETTINGCHANGE" : "")} | {how} | {received}/{presses} | {snips} |");
}

void RestartExplorer()
{
    foreach (var p in Process.GetProcessesByName("explorer")) { p.Kill(); p.WaitForExit(5000); }
    for (int i = 0; i < 50 && Process.GetProcessesByName("explorer").Length == 0; i++) Thread.Sleep(100); // Windows le relance lui-même
    if (Process.GetProcessesByName("explorer").Length == 0) Process.Start("explorer.exe");
    Thread.Sleep(6000);
    Console.WriteLine($"Explorateur relancé, réglage : {Show(Read())}");
}

string CountFile() => Path.Combine(Path.GetTempPath(), "crow-p01-compte");

void AdminTest()
{
    if (!dry) { Apply(0); RestartExplorer(); }
    Native.PeekMessage(out _, 0, 0, 0, 0); // crée la file de messages du fil
    Console.WriteLine($"Impr. écran enregistré={Native.RegisterHotKey(0, HotkeyId, ModNoRepeat, (uint)Vk)} ; Ctrl+Maj+F11 enregistré={Native.RegisterHotKey(0, 2, ModNoRepeat | 6, 0x7A)}");
    int simulated = 0; for (int i = 0; i < 5; i++) { Press((byte)Vk, 0x37, 1); simulated += Pump(500); }
    Console.WriteLine($"Frappes simulées, fenêtre ordinaire : {simulated}/5 ; Outil Capture visible={SnippingVisible()}");
    File.Delete(StopFile()); var count = new int[3]; File.WriteAllText(CountFile(), "0 0 0");
    using var w = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"fenetre {Native.GetCurrentThreadId()}{(dry ? " sec" : "")}") { UseShellExecute = true, Verb = dry ? "" : "runas" })!;
    for (var sw = Stopwatch.StartNew(); sw.Elapsed < TimeSpan.FromMinutes(15) && !File.Exists(StopFile()) && !w.HasExited; Thread.Sleep(5))
        while (Native.PeekMessage(out var m, 0, 0, 0, 1))
        {
            int via = m.message == WmHotkey ? (int)m.wParam - 1 : m.message == 0x8001 ? 2 : -1; if (via < 0) continue;
            count[via]++; Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} reçu par {new[] { "RegisterHotKey, Impr. écran", "RegisterHotKey, Ctrl+Maj+F11", "relais élevé" }[via]}, premier plan : {Native.ForegroundProcess()}");
            for (int i = 0; i < 50; i++) try { File.WriteAllText(CountFile(), string.Join(' ', count)); break; } catch (IOException) { Thread.Sleep(5); }
        }
    string seen = Path.Combine(Path.GetTempPath(), "crow-p01-fenetre.log"); if (File.Exists(seen)) Console.WriteLine(File.ReadAllText(seen));
    Console.WriteLine($"BILAN devant une fenêtre administrateur : Impr. écran par RegisterHotKey={count[0]} ; Ctrl+Maj+F11={count[1]} ; par relais élevé={count[2]}");
}

// Fenêtre administrateur au premier plan. Elle simule les appuis elle-même, puis en demande cinq vrais. Le hook n'est posé qu'à la dernière étape.
void ElevatedWindow(uint thread)
{
    string log = Path.Combine(Path.GetTempPath(), "crow-p01-fenetre.log"); File.Delete(log);
    void Say(string t) { File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {t}\n"); Console.WriteLine("  " + t); }
    string Count() { for (int i = 0; ; i++) try { return File.ReadAllText(CountFile()); } catch (IOException) when (i < 50) { Thread.Sleep(20); } }
    try
    {
        Native.SetConsoleMode(Native.GetStdHandle(-10), 0x0080); // sans « édition rapide » : un clic figerait la fenêtre
        Console.Title = "Essai CROW - fenêtre administrateur";
        Say($"FENÊTRE ADMINISTRATEUR ({Environment.IsPrivilegedProcess}). Cliquez dedans et n'y touchez plus pendant 15 secondes."); Thread.Sleep(5000);
        void Auto(string name, Action press) { for (int i = 0; i < 5; i++) { press(); Thread.Sleep(600); } Say($"{name}, 5 appuis simulés, premier plan {Native.ForegroundProcess()} : compteurs {Count()}"); }
        Auto("Impr. écran", () => Press((byte)Vk, 0x37, 1));
        Auto("Ctrl+Maj+F11", () => { Native.keybd_event(0x11, 0x1D, 0, 0); Native.keybd_event(0x10, 0x2A, 0, 0); Press(0x7A, 0x57, 0); Native.keybd_event(0x10, 0x2A, 2, 0); Native.keybd_event(0x11, 0x1D, 2, 0); });

        void Real(string name)
        {
            Say($"À VOUS ({name}) : appuyez 5 fois sur Impr. écran, une fois par seconde."); Console.Beep();
            int n = 0; bool down = false;
            for (var sw = Stopwatch.StartNew(); n < 5 && sw.Elapsed.TotalSeconds < (dry ? 2 : 60); Thread.Sleep(5))
            {
                bool now = (Native.GetAsyncKeyState(Vk) & 0x8000) != 0;
                if (now && !down) Say($"appui réel {++n}/5, compteurs {Count()}"); down = now;
            }
            Thread.Sleep(700); Say($"{name}, {n} appuis réels : compteurs {Count()}");
        }
        Real("essai 1 sur 2");

        int down2 = 0;
        Native.HookProc proc = (code, w, l) =>
        {
            if (code < 0 || Marshal.ReadInt32(l) != Vk) return Native.CallNextHookEx(0, code, w, l);
            if (w is 0x100 or 0x104) { Native.PostThreadMessage(thread, 0x8001, 0, 0); down2++; }
            return 1;
        };
        new Thread(() => { Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0); while (Native.GetMessage(out _, 0, 0, 0) > 0) { } }) { IsBackground = true }.Start();
        Thread.Sleep(500); Auto("Impr. écran avec relais", () => Press((byte)Vk, 0x37, 1));
        down2 = 0; Say($"À VOUS (essai 2 sur 2) : encore 5 appuis sur Impr. écran."); Console.Beep();
        for (var sw = Stopwatch.StartNew(); down2 < 5 && sw.Elapsed.TotalSeconds < (dry ? 2 : 60); Thread.Sleep(20)) { }
        Thread.Sleep(700); Say($"essai 2 sur 2, {down2} appuis réels vus par le relais : compteurs {Count()}");
        GC.KeepAlive(proc); Say("Terminé, la fenêtre se ferme."); Thread.Sleep(2000);
    }
    catch (Exception e) { Say(e.ToString()); Thread.Sleep(5000); }
    File.WriteAllText(StopFile(), "");
}

HashSet<int> SnippingPids() => Process.GetProcessesByName("SnippingTool").Select(p => p.Id).ToHashSet();

string StopFile() => Path.Combine(Path.GetTempPath(), "crow-p01-stop");

// Observe Impr. écran, et elle seule, puis la laisse passer : dit combien d'appuis ont réellement eu lieu.
void Witness()
{
    string log = Path.Combine(Path.GetTempPath(), "crow-p01-temoin.log");
    void Say(string t) { Console.WriteLine(t); File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {t}\n"); }
    File.Delete(log);
    var presses = new System.Collections.Concurrent.ConcurrentQueue<int>();
    Native.HookProc proc = (code, w, l) =>
    {
        if (code >= 0 && Marshal.ReadInt32(l) == Vk && w is (0x100 or 0x104)) presses.Enqueue(1);
        return Native.CallNextHookEx(0, code, w, l);
    };
    new Thread(() =>
    {
        Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0);
        while (Native.GetMessage(out _, 0, 0, 0) > 0) { }
    }) { IsBackground = true }.Start();
    Say($"Témoin, administrateur : {Environment.IsPrivilegedProcess}");
    Console.WriteLine("\n  FENÊTRE ADMINISTRATEUR\n  Cliquez ici, puis appuyez 5 fois sur Impr. écran, une fois par seconde.\n  Elle se fermera toute seule.\n");
    int n = 0;
    for (var sw = Stopwatch.StartNew(); n < 5 && sw.Elapsed < TimeSpan.FromMinutes(5); Thread.Sleep(20))
        while (presses.TryDequeue(out _)) Say($"APPUI {++n}/5, premier plan : {Native.ForegroundProcess()}");
    Thread.Sleep(3000);
    GC.KeepAlive(proc);
    File.WriteAllText(StopFile(), "");
}

// Le hook vit sur son propre fil, qui ne fait que pomper : Windows ignore un hook trop lent.
void Physical(bool hook)
{
    string log = Path.Combine(Path.GetTempPath(), "crow-p01-manuel.log");
    File.Delete(log);
    File.Delete(StopFile());
    void Say(string t) { Console.WriteLine(t); File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} {t}\n"); }
    var events = new System.Collections.Concurrent.ConcurrentQueue<string>(); // voie de réception
    string status = "";
    using var ready = new ManualResetEventSlim();
    Native.HookProc proc = (code, w, l) =>
    {
        if (code < 0 || Marshal.ReadInt32(l) != Vk) return Native.CallNextHookEx(0, code, w, l);
        if (w is 0x100 or 0x104) events.Enqueue((Marshal.ReadInt32(l, 8) & 0x10) != 0 ? "simulée" : "hook");
        return 1;
    };
    if (!hook) Apply(0);
    new Thread(() =>
    {
        // Les deux voies ensemble : le hook consomme la touche, RegisterHotKey couvre les cas où il est contourné.
        bool hooked = !hook || Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0) != 0;
        bool ok = Native.RegisterHotKey(0, HotkeyId, ModNoRepeat, (uint)Vk) && hooked;
        status = ok ? "installé" : $"échec {Marshal.GetLastWin32Error()}";
        ready.Set();
        while (Native.GetMessage(out var m, 0, 0, 0) > 0)
            if (m.message == WmHotkey) events.Enqueue("RegisterHotKey");
    }) { IsBackground = true }.Start();
    ready.Wait();
    Say($"{(hook ? "Hook + RegisterHotKey" : "RegisterHotKey")} : {status}");

    var seen = SnippingPids();
    int physical = 0, injected = 0, launches = 0;
    string front = "";
    if (hook) Press((byte)Vk, 0x37, 1); // autocontrôle
    var limit = Stopwatch.StartNew();
    Say("PRÊT. Cliquez dans une fenêtre ADMINISTRATEUR, puis appuyez 5 fois sur Impr. écran. Revenez ici et faites Échap pour finir.");
    while (limit.Elapsed < TimeSpan.FromMinutes(10) && !File.Exists(StopFile())
        && !(Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Escape))
    {
        while (events.TryDequeue(out string? via))
        {
            if (via == "simulée") { injected++; Say("Autocontrôle reçu (frappe simulée)"); }
            else Say($"REÇU {++physical} par {via}, premier plan : {Native.ForegroundProcess()}");
        }
        if (Native.ForegroundProcess() is var f && f != front) Say($"Premier plan : {front = f}");
        var now = SnippingPids();
        int fresh = now.Except(seen).Count();
        if (fresh > 0) { launches += fresh; Say($"OUTIL CAPTURE lancé ({fresh} processus), premier plan : {Native.ForegroundProcess()}"); }
        seen.UnionWith(now);
        Thread.Sleep(50);
    }
    Thread.Sleep(1500);
    launches += SnippingPids().Except(seen).Count();
    GC.KeepAlive(proc);
    Say($"BILAN physiques={physical} simulées={injected} lancements Outil Capture={launches}");
}

Console.OutputEncoding = System.Text.Encoding.UTF8;
string mode = args.FirstOrDefault() ?? "";
if (mode == "temoin") { Witness(); return 0; }
if (mode == "fenetre") { ElevatedWindow(uint.Parse(args[1])); return 0; }
if (mode == "admin")
{
    Restore(); File.WriteAllText(backup, Show(Read()));
    try { AdminTest(); } finally { Restore(); if (!dry) RestartExplorer(); }
    return 0;
}
if (mode == "variantes") // RegisterHotKey selon les modificateurs, réglage inchangé, frappes simulées
{
    foreach (uint mod in new uint[] { ModNoRepeat, 0 })
        foreach (int wait in new[] { 300, 3000 })
        {
            bool ok = Native.RegisterHotKey(0, HotkeyId, mod, (uint)Vk); int n = 0, snips = 0; Pump(wait);
            for (int i = 0; i < 3; i++) { Press((byte)Vk, 0x37, 1); n += Pump(900); if (SnippingVisible()) { snips++; Press(0x1B, 0x01, 0); Pump(900); } }
            Native.UnregisterHotKey(0, HotkeyId);
            Console.WriteLine($"mod=0x{mod:X} attente={wait} enregistré={ok} reçus={n}/3 outil={snips}");
        }
    return 0;
}
if (mode is not ("auto" or "hook" or "manuel" or "hotkey" or "restore")) { Console.WriteLine("Usage : auto | hook | manuel | hotkey | restore"); return 1; }
Restore(); // reste d'une exécution interrompue
if (mode == "restore") return 0;
if (SnippingVisible()) { Console.WriteLine("Fermez d'abord l'Outil Capture."); return 1; }

File.WriteAllText(backup, Show(Read()));
Console.WriteLine($"État d'origine : {Show(Read())}");
Console.CancelKeyPress += (_, _) => Restore();
try
{
    if (mode == "auto")
    {
        Console.WriteLine("| Réglage | RegisterHotKey | Reçus | Outil Capture ouvert |\n|---|---|---|---|");
        Control();
        Scenario(null, 5);
        Scenario(1, 5);
        Scenario(0, 5);
        Scenario(0, 5, broadcast: true);
        Scenario(null, 20, hook: true);
    }
    else if (mode == "hook")
    {
        Console.WriteLine("| Réglage | Méthode | Reçus | Outil Capture ouvert |\n|---|---|---|---|");
        Scenario(null, 20, hook: true);
        Scenario(null, 20, hook: true);
    }
    else Physical(mode == "manuel");
}
finally { Restore(); }
return 0;

static class Native
{
    public struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public int x, y; }
    public delegate nint HookProc(int code, nint w, nint l);
    [DllImport("user32", SetLastError = true, EntryPoint = "SetWindowsHookExW")] public static extern nint SetWindowsHookEx(int id, HookProc p, nint mod, uint thread);
    [DllImport("user32")] public static extern nint CallNextHookEx(nint h, int code, nint w, nint l);
    [DllImport("user32")] public static extern bool UnhookWindowsHookEx(nint h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandle(string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint SendMessageTimeout(nint h, uint msg, nint w, string l, uint flags, uint ms, out nint r);
    [DllImport("user32")] public static extern bool PostThreadMessage(uint thread, uint msg, nint w, nint l);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32")] public static extern nint GetStdHandle(int n);
    [DllImport("kernel32")] public static extern bool SetConsoleMode(nint h, uint mode);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vk);
    public delegate bool EnumProc(nint h, nint l);
    [DllImport("user32", SetLastError = true)] public static extern bool RegisterHotKey(nint h, int id, uint mod, uint vk);
    [DllImport("user32")] public static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32", EntryPoint = "PeekMessageW")] public static extern bool PeekMessage(out MSG m, nint h, uint min, uint max, uint remove);
    [DllImport("user32", EntryPoint = "GetMessageW")] public static extern int GetMessage(out MSG m, nint h, uint min, uint max);
    [DllImport("user32")] public static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32")] public static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint h, int attr, out int v, int size);
    public static string ForegroundProcess()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            // L'accès complet est refusé depuis un processus normal vers un processus élevé ou protégé.
            try { _ = p.Handle; return p.ProcessName; }
            catch (System.ComponentModel.Win32Exception) { return p.ProcessName + " (ÉLEVÉ)"; }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return "?"; }
    }
}
