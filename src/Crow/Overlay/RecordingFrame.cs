using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Crow.Capture;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Cadre de la zone filmée, absent de la vidéo. Quatre bandes plutôt qu'une grande fenêtre transparente : rien ne couvre la zone, et les clics passent au travers.</summary>
sealed class RecordingFrame : IDisposable
{
    readonly List<HwndSource> sides = [];
    readonly List<Border> cores = [];

    public RecordingFrame(PixelRect zone)
    {
        var all = Displays.All();
        double scale = all.Where(d => !d.Bounds.Intersect(zone).IsEmpty).Select(d => d.Scale).DefaultIfEmpty(1).Max();
        var places = Sides(zone, [.. all.Select(d => d.Bounds)], (int)Math.Round(4 * scale));
        foreach (var r in places)
        {
            var core = new Border { Background = Mark.Amber };
            var side = new HwndSource(new HwndSourceParameters(Strings.RecordingTitle, r.Width, r.Height)
            {
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = (int)(WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW),
                UsesPerPixelOpacity = true,
                PositionX = r.X,
                PositionY = r.Y,
            })
            { RootVisual = new Border { Background = Mark.Ink, Padding = new(1), UseLayoutRounding = true, Child = core } }; // bord d'encre, cœur de couleur : visible sur tout fond
            sides.Add(side);
            cores.Add(core);
            if (!PInvoke.SetWindowDisplayAffinity((HWND)side.Handle, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) { Log.Info("Cadre de la vidéo refusé : il serait filmé"); Dispose(); return; }
        }
        foreach (var (side, r) in sides.Zip(places))
            PInvoke.SetWindowPos((HWND)side.Handle, (HWND)(nint)(-1), r.X, r.Y, r.Width, r.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW); // -1 : au-dessus de tout
    }

    /// <param name="filming">Rouge pendant que l'on filme ; ambre avant le départ et en pause.</param>
    public void Paint(bool filming) { foreach (var c in cores) c.Background = filming ? Mark.Red : Mark.Amber; }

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

    public void Dispose()
    {
        foreach (var s in sides) s.Dispose();
        sides.Clear();
        cores.Clear();
    }
}
