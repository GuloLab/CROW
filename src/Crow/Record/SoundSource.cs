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
    readonly Func<long, long?> at;
    readonly ManualResetEventSlim stop = new();
    readonly long since = Environment.TickCount64;
    volatile bool ready, missing, loud;

    public SoundTrack Track { get; } = new();
    public bool Microphone => input.Microphone;

    /// <summary>Le premier essai a eu lieu, réussi ou non.</summary>
    public bool Ready => ready;

    /// <summary>Introuvable, débranché ou refusé par Windows en ce moment.</summary>
    public bool Missing => missing;

    /// <summary>Rien d'entendu du tout, pas même un souffle, en cinq secondes : sans doute coupé, ou un casque posé sur sa base. Un silence plus tard est normal : certains micros coupent le bruit entre deux phrases.</summary>
    public bool Mute => !missing && !loud && Environment.TickCount64 - since > 5000;

    /// <param name="at">Place dans la vidéo d'un instant de <see cref="RecordClock.Now"/> ; null s'il n'est pas filmé.</param>
    public SoundSource(SoundInput input, Func<long, long?> at)
    {
        (this.input, this.at) = (input, at);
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
                if (!loud && !silent && block.ContainsAnyExceptInRange(-0.00002f, 0.00002f)) loud = true; // −94 dB : même filtré, un micro ouvert fait mieux
                if (at(heard) is { } t) Track.Place(block, t * (SoundTrack.Rate / 1e7), silent); else Track.Break();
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
