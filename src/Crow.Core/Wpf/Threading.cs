namespace System.Windows.Threading;

/// <summary>Minuteur du fil d'interface : rappelle sur le fil qui l'a créé.</summary>
public sealed class DispatcherTimer
{
    readonly SynchronizationContext? home = SynchronizationContext.Current;
    readonly Timer timer;
    int turn;

    public DispatcherTimer() => timer = new(_ =>
    {
        int asked = Volatile.Read(ref turn);
        void Run() { if (IsEnabled && asked == turn) Tick?.Invoke(this, EventArgs.Empty); } // arrêté entre-temps : rien
        if (home is null) Run(); else home.Post(_ => Run(), null);
    });

    public event EventHandler? Tick;
    public TimeSpan Interval { get; set; }
    public bool IsEnabled { get; private set; }
    public void Start() { turn++; IsEnabled = true; timer.Change(Interval, Interval); }
    public void Stop() { turn++; IsEnabled = false; timer.Change(Timeout.Infinite, Timeout.Infinite); }
}
