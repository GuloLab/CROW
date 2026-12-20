using Crow.Shell;

namespace Crow.Record;

/// <summary>Écoute le son de l'ordinateur ou le micro par PulseAudio, que PipeWire imite. Un périphérique absent ou débranché donne du silence, puis est rouvert (REC-10).</summary>
sealed class SoundSource : IDisposable
{
    const int Retry = 500; // ms
    readonly SoundInput input;
    readonly Func<long, long?> at;
    readonly ManualResetEventSlim stop = new();
    readonly long since = Environment.TickCount64;
    volatile bool ready, missing, loud;

    public SoundTrack Track { get; } = new();
    public bool Microphone => input.Microphone;

    /// <summary>Le premier essai a eu lieu, réussi ou non.</summary>
    public bool Ready => ready;

    /// <summary>Introuvable ou débranché en ce moment.</summary>
    public bool Missing => missing;

    /// <summary>Rien d'entendu du tout en cinq secondes : sans doute coupé.</summary>
    public bool Mute => !missing && !loud && Environment.TickCount64 - since > 5000;

    /// <param name="at">Place dans la vidéo d'un instant de <see cref="RecordClock.Now"/> ; null s'il n'est pas filmé.</param>
    public SoundSource(SoundInput input, Func<long, long?> at)
    {
        (this.input, this.at) = (input, at);
        new Thread(Run) { Name = input.Microphone ? "Micro" : "Son", IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }

    void Run()
    {
        while (!stop.IsSet)
        {
            try { Listen(); }
            catch (Exception e)
            {
                if (!missing) Log.Error(input.Microphone ? "Micro" : "Son de l'ordinateur", e); // une fois, pas à chaque essai
                (missing, ready) = (true, true);
                stop.Wait(Retry);
            }
        }
        if (Track.Late > 0) Log.Info($"{Thread.CurrentThread.Name} : {Track.Late} échantillons en retard");
    }

    void Listen()
    {
        using var chain = new Chain($"pulsesrc name=source client-name=CROW buffer-time=200000 latency-time=10000 ! audioconvert ! audioresample ! audio/x-raw,format=F32LE,layout=interleaved,rate={SoundTrack.Rate},channels=2 ! appsink name=out sync=false max-buffers=400 drop=true");
        // Le son de l'ordinateur est ce que joue la sortie par défaut.
        chain.Set("source", "device", input.Device ?? (input.Microphone ? "@DEFAULT_SOURCE@" : "@DEFAULT_MONITOR@")).UseClock().Play();
        if (!chain.Ready(3000)) chain.Check();
        (missing, ready) = (false, true);
        float[] block = [];
        while (!stop.IsSet)
        {
            using var sample = chain.Pull("out", 100);
            if (sample is null) { chain.Check(); if (chain.IsDone("out")) throw new IOException("Son arrêté."); continue; }
            int count = sample.Length / 4;
            if (block.Length < count) block = new float[count];
            var data = block.AsSpan(0, count);
            sample.CopyTo(data);
            if (!loud && data.ContainsAnyExceptInRange(-0.00002f, 0.00002f)) loud = true; // −94 dB
            if (at((chain.Start + sample.Time) / 100) is { } t) Track.Place(data, t * (SoundTrack.Rate / 1e7)); else Track.Break();
        }
    }

    public void Dispose() => stop.Set();
}
