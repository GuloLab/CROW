using Crow.Shell;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Crow.Record;

/// <param name="Device">Identifiant Windows ; null pour le périphérique par défaut, suivi s'il change.</param>
readonly record struct SoundInput(bool Microphone, string? Device = null);

/// <summary>Écoute le son de l'ordinateur ou le micro, sans jamais arrêter la vidéo : un périphérique absent ou débranché donne du silence, puis est rouvert (REC-10).</summary>
sealed class SoundSource : IDisposable
{
    const int Retry = 500; // ms, entre deux essais ou deux contrôles du périphérique par défaut
    readonly SoundInput input;
    readonly Func<long> start;
    readonly ManualResetEventSlim stop = new();
    volatile bool ready, missing;
    long loud = Environment.TickCount64; // dernier son perceptible

    public SoundTrack Track { get; } = new();
    public bool Microphone => input.Microphone;

    /// <summary>Le premier essai a eu lieu, réussi ou non.</summary>
    public bool Ready => ready;

    /// <summary>Introuvable, débranché ou refusé par Windows en ce moment.</summary>
    public bool Missing => missing;

    /// <summary>Rien d'entendu depuis cinq secondes, pas même un souffle : sans doute coupé, ou un casque posé sur sa base.</summary>
    public bool Mute => !missing && Environment.TickCount64 - Volatile.Read(ref loud) > 5000;

    /// <param name="start">Heure de la première image, en unités de 100 ns de QueryPerformanceCounter ; 0 tant qu'elle n'est pas là.</param>
    public SoundSource(SoundInput input, Func<long> start)
    {
        (this.input, this.start) = (input, start);
        new Thread(Run) { Name = input.Microphone ? "Micro" : "Son", IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }

    public static bool HasMicrophone
    {
        get { using var devices = new MMDeviceEnumerator(); return devices.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console); }
    }

    MMDevice Find(MMDeviceEnumerator devices) => input.Device is { } id ? devices.GetDevice(id) : devices.GetDefaultAudioEndpoint(input.Microphone ? DataFlow.Capture : DataFlow.Render, Role.Console);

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

    /// <summary>Jusqu'à l'arrêt, ou jusqu'à ce qu'un autre périphérique devienne celui par défaut.</summary>
    unsafe void Listen()
    {
        using var devices = new MMDeviceEnumerator();
        using var device = Find(devices);
        using var client = device.CreateAudioClient();
        // Windows convertit lui-même la cadence et les canaux : un son 5.1 garde sa voie centrale.
        var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality | (input.Microphone ? 0 : AudioClientStreamFlags.Loopback);
        client.Initialize(AudioClientShareMode.Shared, flags, 2_000_000, 0, WaveFormat.CreateIeeeFloatWaveFormat(SoundTrack.Rate, 2), Guid.Empty);
        using var capture = client.AudioCaptureClient;
        client.Start();
        (missing, ready) = (false, true);
        long check = Environment.TickCount64 + Retry;
        while (!stop.Wait(5))
        {
            while (capture.GetNextPacketSize() > 0)
            {
                nint data = capture.GetBuffer(out int count, out var state, out _, out long heard);
                var block = new ReadOnlySpan<float>((void*)data, count * 2);
                bool silent = state.HasFlag(AudioClientBufferFlags.Silent);
                if (!silent && block.ContainsAnyExceptInRange(-0.00002f, 0.00002f)) Volatile.Write(ref loud, Environment.TickCount64); // −94 dB : même filtré, un micro ouvert fait mieux
                if (start() is var t and not 0) Track.Place(block, (heard - t) * (SoundTrack.Rate / 1e7), silent);
                capture.ReleaseBuffer(count);
            }
            if (input.Device is not null || Environment.TickCount64 < check) continue;
            check += Retry;
            using var now = Find(devices);
            if (now.ID != device.ID) return;
        }
    }

    public void Dispose() => stop.Set();
}
