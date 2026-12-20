using Crow.Capture;
using Crow.Record;
using Crow.Resources;

namespace Crow.Overlay;

// Ce que disent la barre et le cadre de la vidéo, sans fenêtre.
partial class RecordingBar
{
#if WINDOWS
    static string NoMicrophone => Strings.RecordingMicrophoneTip;
    static string Mute => Strings.RecordingMuteTip;
    static string NoWebcam => Strings.RecordingWebcamTip;
#else
    static string NoMicrophone => Strings.DeskMicrophoneTip;
    static string Mute => Strings.DeskMuteTip;
    static string NoWebcam => Strings.DeskWebcamTip;
#endif

    /// <summary>Ce qui manque à la vidéo en cours, une ligne par défaut ; vide si tout va bien.</summary>
    static string Problems(Recorder recorder, Webcam? camera) => string.Join("\n", new[] { recorder.IsMissing(microphone: true) ? NoMicrophone : recorder.IsMicrophoneMute ? Mute : null, recorder.IsMissing(microphone: false) ? Strings.RecordingSoundTip : null, camera?.Missing == true ? NoWebcam : null, recorder.Hardware == false ? Strings.RecordingSoftwareTip : null }.OfType<string>());

    /// <summary>1:05, ou 1:02:05 au-delà d'une heure.</summary>
    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}

partial class RecordingFrame
{
    /// <summary>Haut, bas, gauche, droite. Autour de la zone ; à l'intérieur là où elle touche le bord de son écran, car dehors il n'y a rien, ou un autre écran.</summary>
    internal static PixelRect[] Sides(PixelRect z, PixelRect[] displays, int thick)
    {
        PixelRect[] mine = [.. displays.Where(d => !d.Intersect(z).IsEmpty)];
        int Out(PixelRect strip) => Array.Exists(mine, d => !d.Intersect(strip).IsEmpty) ? thick : 0;
        var outer = PixelRect.FromEdges(
            z.X - Out(new(z.X - thick, z.Y, thick, z.Height)), z.Y - Out(new(z.X, z.Y - thick, z.Width, thick)),
            z.Right + Out(new(z.Right, z.Y, thick, z.Height)), z.Bottom + Out(new(z.X, z.Bottom, z.Width, thick)));
        int tall = Math.Max(1, outer.Height - 2 * thick);
        return [new(outer.X, outer.Y, outer.Width, thick), new(outer.X, outer.Bottom - thick, outer.Width, thick), new(outer.X, outer.Y + thick, thick, tall), new(outer.Right - thick, outer.Y + thick, thick, tall)];
    }
}
