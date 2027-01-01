using System.Runtime.InteropServices;

namespace Crow.Record;

/// <summary>Image ou son sorti d'une <see cref="Chain"/> ; en nanosecondes, négatif si l'heure est inconnue.</summary>
sealed unsafe class Sample(nint handle) : IDisposable
{
    nint Buffer => Gst.gst_sample_get_buffer(handle);
    // GstBuffer : 64 octets d'en-tête, la réserve, puis pts, dts et durée. Un fichier peut décaler ses heures : le segment dit où l'on en est de la vidéo.
    public long Time => ((long*)Buffer)[9] is var t and >= 0 && Gst.gst_segment_to_stream_time(Gst.gst_sample_get_segment(handle), 3, t) is var real and >= 0 ? real : ((long*)Buffer)[9];
    public long Duration => ((long*)Buffer)[11];
    public int Length => (int)Gst.gst_buffer_get_size(Buffer);

    /// <summary>Taille, cadence… : un entier de la description du format ; 0 s'il n'y est pas.</summary>
    public int this[string field] => Gst.gst_structure_get_int(Gst.gst_caps_get_structure(Gst.gst_sample_get_caps(handle), 0), field, out int value) != 0 ? value : 0;

    /// <exception cref="InvalidDataException">Moins de contenu que n'en annonce le format.</exception>
    public void CopyTo<T>(Span<T> to) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(to);
        fixed (byte* p = bytes) if (Gst.gst_buffer_extract(Buffer, 0, p, (nuint)bytes.Length) != (nuint)bytes.Length) throw new InvalidDataException("Image plus petite qu'annoncé.");
    }

    /// <summary>Taille d'une image de 32 bits par pixel ; vide si ce bloc n'en a pas.</summary>
    public (int Width, int Height) Picture => this["width"] is > 0 and var w && this["height"] is > 0 and var h && Lines is var (from, stride) && from + (long)stride * (h - 1) + w * 4 <= Length ? (w, h) : default;

    /// <param name="to">De la taille de <see cref="Picture"/>, sans marge : les lignes du bureau sont parfois plus longues que l'image.</param>
    public void CopyPicture(Span<byte> to)
    {
        var (from, stride) = Lines;
        int wide = this["width"] * 4;
        if (stride == wide) Extract(from, to);
        else for (int y = 0; y < to.Length / wide; y++) Extract(from + (long)y * stride, to.Slice(y * wide, wide));
    }

    // GstVideoMeta : 48 octets, puis la place et la longueur des lignes de chaque plan.
    (long From, int Stride) Lines => Gst.gst_buffer_get_video_meta(Buffer) is var about and not 0 ? (((long*)about)[6], ((int*)about)[20]) : (0, this["width"] * 4);

    void Extract(long from, Span<byte> to) { fixed (byte* p = to) if (Gst.gst_buffer_extract(Buffer, (nuint)from, p, (nuint)to.Length) != (nuint)to.Length) throw new InvalidDataException("Image plus petite qu'annoncé."); }

    public void Dispose() { if (handle != 0) Gst.gst_mini_object_unref(handle); handle = 0; }
}

/// <summary>Une chaîne de GStreamer : des éléments reliés, de la source à la sortie. Tout ce qui vient de l'extérieur, comme un chemin, passe par <see cref="Set"/>, jamais par le texte.</summary>
sealed unsafe class Chain : IDisposable
{
    const int Null = 1, Paused = 3, Playing = 4, Eos = 1, Error = 2, SeekDone = 1 << 21, Time = 3;
    readonly nint handle, bus;
    readonly Dictionary<string, nint> elements = [];
    internal bool IsClosed { get; private set; }

    /// <param name="text">Écrit comme pour gst-launch-1.0.</param>
    public Chain(string text)
    {
        Gst.Start();
        nint error = 0;
        handle = Gst.gst_parse_launch(text, &error);
        if (error != 0) { string why = Reason(error); if (handle != 0) Gst.gst_object_unref(handle); throw new InvalidOperationException(why); } // un élément manque
        bus = Gst.gst_element_get_bus(handle);
    }

    nint At(string name) => elements.TryGetValue(name, out nint e) ? e : elements[name] = Gst.gst_bin_get_by_name(handle, name) is var found and not 0 ? found : throw new InvalidOperationException($"Élément {name} absent.");

    public Chain Set(string element, string property, string value) { Gst.gst_util_set_object_arg(At(element), property, value); return this; }

    /// <summary>Date tout à l'horloge de <see cref="RecordClock.Now"/>.</summary>
    public Chain UseClock() { nint clock = Gst.gst_system_clock_obtain(); Gst.gst_pipeline_use_clock(handle, clock); Gst.gst_object_unref(clock); return this; }
    /// <summary>Heure de <see cref="RecordClock.Now"/> à laquelle cette chaîne a démarré, en nanosecondes.</summary>
    public long Start => Gst.gst_element_get_base_time(handle);

    public Chain Play() => Go(Playing);
    public Chain Pause() => Go(Paused);
    /// <summary>Libérée si elle ne démarre pas : l'appelant ne la tient pas encore.</summary>
    Chain Go(int state)
    {
        if (Gst.gst_element_set_state(handle, state) != 0) return this;
        try { Check(); throw new InvalidOperationException("GStreamer refuse de démarrer."); }
        finally { Dispose(); }
    }

    /// <exception cref="Exception">Ce qui a arrêté la chaîne, si elle l'est.</exception>
    public void Check() => Wait(Error, 0);

    /// <summary>Vrai si tout a été lu, ou écrit.</summary>
    /// <param name="nanoseconds">Attente au plus ; −1 : sans limite.</param>
    public bool Ended(long nanoseconds = 0) => Wait(Eos | Error, nanoseconds);
    /// <summary>Vrai si un déplacement demandé vient de finir.</summary>
    public bool Sought() => Wait(SeekDone | Error, 0);

    bool Wait(int types, long nanoseconds)
    {
        nint message = Gst.gst_bus_timed_pop_filtered(bus, (ulong)nanoseconds, types);
        if (message == 0) return false;
        try { if (((int*)message)[16] == Error) { nint error = 0; Gst.gst_message_parse_error(message, &error, null); Throw(error); } }
        finally { Gst.gst_mini_object_unref(message); }
        return true;
    }

    static void Throw(nint error)
    {
        bool full = *(uint*)error == Gst.gst_resource_error_quark() && ((int*)error)[1] == 14; // GST_RESOURCE_ERROR_NO_SPACE_LEFT
        string why = Reason(error);
        throw full ? LostVideos.Full() : new InvalidDataException(why);
    }

    static string Reason(nint error) { string why = Marshal.PtrToStringUTF8(((nint*)error)[1]) ?? ""; Gst.g_error_free(error); return why; }

    /// <summary>Attend la suite ; null si rien n'est venu à temps, ou s'il n'y a plus rien.</summary>
    public Sample? Pull(string sink, int milliseconds) => Gst.gst_app_sink_try_pull_sample(At(sink), (ulong)milliseconds * 1_000_000) is var s and not 0 ? new(s) : null;
    /// <summary>L'image montrée à l'arrêt, avant de lire ou après un déplacement.</summary>
    public Sample? PullStill(string sink, int milliseconds) => Gst.gst_app_sink_try_pull_preroll(At(sink), (ulong)milliseconds * 1_000_000) is var s and not 0 ? new(s) : null;
    public bool IsDone(string sink) => Gst.gst_app_sink_is_eos(At(sink)) != 0;

    /// <summary>Tout ce que reçoit cette sortie, dans l'ordre. Lève l'erreur qui l'interrompt.</summary>
    public IEnumerable<Sample> All(string sink)
    {
        while (true)
        {
            if (Pull(sink, 200) is { } sample) { yield return sample; continue; }
            Check();
            if (IsDone(sink)) yield break;
        }
    }

    /// <summary>Donne un bloc à une entrée, sans jamais attendre.</summary>
    public void Push<T>(string source, ReadOnlySpan<T> data, long time, long duration) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        nint buffer = Gst.gst_buffer_new_allocate(0, (nuint)bytes.Length, 0);
        if (buffer == 0) throw new OutOfMemoryException();
        fixed (byte* p = bytes) Gst.gst_buffer_fill(buffer, 0, p, (nuint)bytes.Length);
        (((long*)buffer)[9], ((long*)buffer)[11]) = (time, duration);
        if (Gst.gst_app_src_push_buffer(At(source), buffer) != 0) { Check(); throw new IOException("GStreamer s'est arrêté."); }
    }
    /// <summary>Octets qui attendent encore à cette entrée.</summary>
    public long Waiting(string source) => (long)Gst.gst_app_src_get_current_level_bytes(At(source));
    public void End(string source) => Gst.gst_app_src_end_of_stream(At(source));

    /// <summary>Va à cet instant exact. Attend que la chaîne soit prête.</summary>
    public void Seek(long nanoseconds) => Gst.gst_element_seek_simple(handle, Time, 1 | 2, nanoseconds); // vider, exact
    /// <summary>Attend que la chaîne ait sa première image.</summary>
    public bool Ready(int milliseconds) => Gst.gst_element_get_state(handle, null, null, (ulong)milliseconds * 1_000_000) == 1;
    public long Position => Gst.gst_element_query_position(handle, Time, out long at) != 0 ? at : -1;

    public void Dispose()
    {
        if (IsClosed) return;
        IsClosed = true;
        Gst.gst_element_set_state(handle, Null);
        foreach (nint e in elements.Values) Gst.gst_object_unref(e);
        Gst.gst_object_unref(bus);
        Gst.gst_object_unref(handle);
    }
}

/// <summary>GStreamer, présent sur la plupart des bureaux Linux : il encode, relit, et écoute le son. CROW ne l'embarque pas.</summary>
static unsafe partial class Gst
{
    static readonly Lazy<bool> started = new(() => { gst_init(0, 0); return true; });
    internal static void Start() => _ = started.Value;

    /// <summary>Le premier de ces éléments qui est installé ; null s'il n'y en a aucun.</summary>
    public static string? First(params string[] names) => names.FirstOrDefault(Has);
    static bool Has(string name) { Start(); nint f = gst_element_factory_find(name); if (f != 0) gst_object_unref(f); return f != 0; }

    /// <summary>Encodeurs H.264, à essayer dans l'ordre.</summary>
    internal static readonly string[] Hardware = ["nvh264enc", "vah264enc"], Software = ["x264enc", "openh264enc"], Aac = ["avenc_aac", "voaacenc"];

    /// <summary>Encodeurs d'un format, à essayer dans l'ordre, et ce qui prépare leur sortie pour le MP4.</summary>
    internal static (string[] Hardware, string[] Software, string Parser) Encoders(VideoFormat format) => format switch
    {
        VideoFormat.Hevc => (["nvh265enc", "vah265enc"], ["x265enc"], "h265parse"),
        VideoFormat.Av1 => (["nvav1enc", "vaav1enc"], ["svtav1enc", "av1enc"], "av1parse"),
        _ => (Hardware, Software, "h264parse"),
    };

    /// <summary>Ce qu'il faut installer pour filmer ; vide si rien ne manque.</summary>
    /// <summary>Entre la lecture d'un fichier et ses deux pistes. Elle s'agrandit quand l'une attend l'autre ; des files ordinaires, pleines, se bloqueraient à jamais.</summary>
    public const string Both = "multiqueue name=both max-size-buffers=20 max-size-bytes=0 max-size-time=0";

    public static string Missing => missing.Value;
    static readonly Lazy<string> missing = new(() =>
    {
        try
        {
            List<string> all = [.. new[] { "appsrc", "videoconvert", "mp4mux", "qtdemux", "h264parse", "aacparse", "pulsesrc" }.Where(e => !Has(e))];
            if (First([.. Hardware, .. Software]) is null) all.Add("x264enc");
            if (First(Aac) is null) all.Add("avenc_aac");
            return string.Join(", ", all);
        }
        catch (DllNotFoundException) { return "GStreamer"; }
    });

    const string Lib = "libgstreamer-1.0.so.0", App = "libgstapp-1.0.so.0", Video = "libgstvideo-1.0.so.0";
    [LibraryImport(Lib)] internal static partial void gst_init(nint count, nint args);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] internal static partial nint gst_parse_launch(string text, nint* error);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] internal static partial nint gst_element_factory_find(string name);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] internal static partial nint gst_bin_get_by_name(nint bin, string name);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] internal static partial void gst_util_set_object_arg(nint element, string name, string value);
    [LibraryImport(Lib)] internal static partial nint gst_element_get_bus(nint element);
    [LibraryImport(Lib)] internal static partial int gst_element_set_state(nint element, int state);
    [LibraryImport(Lib)] internal static partial int gst_element_get_state(nint element, int* state, int* pending, ulong wait);
    [LibraryImport(Lib)] internal static partial long gst_element_get_base_time(nint element);
    [LibraryImport(Lib)] internal static partial int gst_element_query_position(nint element, int format, out long at);
    [LibraryImport(Lib)] internal static partial int gst_element_seek_simple(nint element, int format, int flags, long to);
    [LibraryImport(Lib)] internal static partial nint gst_system_clock_obtain();
    [LibraryImport(Lib)] internal static partial void gst_pipeline_use_clock(nint pipeline, nint clock);
    [LibraryImport(Lib)] internal static partial nint gst_bus_timed_pop_filtered(nint bus, ulong wait, int types);
    [LibraryImport(Lib)] internal static partial void gst_message_parse_error(nint message, nint* error, nint* detail);
    [LibraryImport(Lib)] internal static partial uint gst_resource_error_quark();
    [LibraryImport(Lib)] internal static partial void gst_object_unref(nint o);
    [LibraryImport(Lib)] internal static partial void gst_mini_object_unref(nint o);
    [LibraryImport(Lib)] internal static partial nint gst_sample_get_buffer(nint sample);
    [LibraryImport(Lib)] internal static partial nint gst_sample_get_caps(nint sample);
    [LibraryImport(Lib)] internal static partial nint gst_sample_get_segment(nint sample);
    [LibraryImport(Lib)] internal static partial long gst_segment_to_stream_time(nint segment, int format, long at);
    [LibraryImport(Lib)] internal static partial nint gst_caps_get_structure(nint caps, uint index);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] internal static partial int gst_structure_get_int(nint structure, string field, out int value);
    [LibraryImport(Lib)] internal static partial nint gst_buffer_new_allocate(nint allocator, nuint size, nint options);
    [LibraryImport(Lib)] internal static partial nuint gst_buffer_get_size(nint buffer);
    [LibraryImport(Lib)] internal static partial nuint gst_buffer_extract(nint buffer, nuint from, void* to, nuint size);
    [LibraryImport(Lib)] internal static partial nuint gst_buffer_fill(nint buffer, nuint at, void* from, nuint size);
    [LibraryImport(Video)] internal static partial nint gst_buffer_get_video_meta(nint buffer);
    [LibraryImport(App)] internal static partial nint gst_app_sink_try_pull_sample(nint sink, ulong wait);
    [LibraryImport(App)] internal static partial nint gst_app_sink_try_pull_preroll(nint sink, ulong wait);
    [LibraryImport(App)] internal static partial int gst_app_sink_is_eos(nint sink);
    [LibraryImport(App)] internal static partial int gst_app_src_push_buffer(nint source, nint buffer);
    [LibraryImport(App)] internal static partial ulong gst_app_src_get_current_level_bytes(nint source);
    [LibraryImport(App)] internal static partial int gst_app_src_end_of_stream(nint source);
    [LibraryImport("libglib-2.0.so.0")] internal static partial void g_error_free(nint error);
}
