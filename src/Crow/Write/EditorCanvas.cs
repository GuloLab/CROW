using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;

namespace Crow.Write;

/// <summary>Surface d'édition : affiche le document, avec zoom et déplacement. À 100 %, un pixel de l'image vaut un pixel de l'écran.</summary>
public sealed class EditorCanvas : FrameworkElement
{
    public const double MinZoom = 0.1, MaxZoom = 8;
    CrowDocument? document;
    BitmapSource? source;
    Vector origin; // coin du cadre dans la surface, en pixels entiers de l'écran : l'image reste nette
    bool fitted = true;
    Point? grabbed;
    IReadOnlyList<Point> handles = [];
    PixelRect? frame;
    Annotation? chosen;
    IReadOnlyList<Rect> marks = [];
    Rect? marquee;
    IReadOnlyList<(Point From, Point To)> guides = [];

    public EditorCanvas() => (ClipToBounds, UseLayoutRounding, Focusable) = (true, true, true);

    /// <summary>Sans lui, un lecteur d'écran n'annoncerait que la fenêtre.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    public double Zoom { get; private set; } = 1;
    public event Action? ViewChanged;

    /// <param name="handles">Poignées de l'annotation choisie, en pixels de l'image ; elles ne font pas partie du document.</param>
    /// <param name="frame">Cadre en cours de réglage : le reste de l'image est assombri.</param>
    /// <param name="chosen">Annotation seule choisie : elle montre sa poignée de rotation.</param>
    /// <param name="marks">Cadres des annotations choisies ensemble.</param>
    /// <param name="marquee">Cadre en cours de tracé.</param>
    /// <param name="guides">Alignements trouvés pendant le geste.</param>
    public void Show(CrowDocument document, BitmapSource source, IReadOnlyList<Point>? handles = null, PixelRect? frame = null, Annotation? chosen = null, IReadOnlyList<Rect>? marks = null, Rect? marquee = null, IReadOnlyList<(Point From, Point To)>? guides = null)
    {
        var corner = this.document is null ? default(Point?) : Corner;
        (this.document, this.source, this.handles, this.frame) = (document, source, handles ?? [], frame);
        if (corner is { } old) origin += (Corner - old) * Zoom; // l'image ne bouge pas quand le cadre change
        (this.chosen, this.marks, this.marquee, this.guides) = (chosen, marks ?? [], marquee, guides ?? []);
        Place();
    }

    /// <summary>Image entière visible, sans jamais l'agrandir ; suit la taille de la fenêtre jusqu'au prochain zoom.</summary>
    public void Fit() { fitted = true; Place(); }

    /// <param name="at">Point de la surface qui ne doit pas bouger.</param>
    public void SetZoom(double zoom, Point at)
    {
        var fixedPoint = ToImage(at);
        fitted = false;
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        Zoom = Math.Abs(zoom - Math.Round(zoom)) < 0.01 ? Math.Round(zoom) : zoom; // retombe juste sur 100 % malgré les arrondis
        origin = (Vector)at * Dpi - (fixedPoint - Corner) * Zoom;
        Place();
    }

    /// <param name="by">Dans l'unité de la surface.</param>
    public void Pan(Vector by) { origin += by * Dpi; Place(); }

    /// <summary>Point de la surface → pixel de l'image d'origine.</summary>
    public Point ToImage(Point at) => Corner + ((Vector)at * Dpi - origin) / Zoom;

    /// <summary>Pixel de l'image d'origine → point de la surface.</summary>
    public Point FromImage(Point p) => (Point)(((p - Corner) * Zoom + origin) / Dpi);

    /// <summary>Longueur dans la surface → longueur dans l'image.</summary>
    public double ImageLength(double length) => length * Dpi / Zoom;

    static readonly Brush Shade = (Brush)new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)).GetAsFrozen();
    static readonly Pen FrameEdge = DocumentRenderer.Pen(Brushes.Black, 1), FrameDash = (Pen)new Pen(Brushes.White, 1) { DashStyle = new([4, 4], 0) }.GetAsFrozen(); // visible sur tout fond
    static readonly Pen GuideEdge = DocumentRenderer.Pen(Overlay.Mark.Ink, 3), GuideLine = DocumentRenderer.Pen(Overlay.Mark.Amber, 1);
    const double KnobDistance = EditorSession.KnobReach * EditorWindow.HandleReach;
    static readonly Pen HandleEdge = DocumentRenderer.Pen(Brushes.Black, 1.5);
    double Dpi => VisualTreeHelper.GetDpi(this).DpiScaleX;
    /// <summary>Place du cadre ajouté autour de l'image.</summary>
    int Margins => document?.Finish?.Margin ?? 0;
    Point Corner => document is null ? default : new(document.Crop.X - Margins, document.Crop.Y - Margins);

    /// <summary>Centre l'image si elle tient dans la surface, sinon empêche de la faire sortir.</summary>
    void Place()
    {
        if (document is null) return;
        double width = ActualWidth * Dpi, height = ActualHeight * Dpi, across = document.Crop.Width + 2 * Margins, down = document.Crop.Height + 2 * Margins;
        if (fitted) Zoom = Math.Max(MinZoom, Math.Min(1, Math.Min(width / across, height / down)));
        origin = new(Along(origin.X, width, across * Zoom), Along(origin.Y, height, down * Zoom));
        // Pixels visibles à 100 % et dès 200 % ; entre les deux, ils seraient de tailles inégales.
        RenderOptions.SetBitmapScalingMode(this, Zoom is 1 or >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        InvalidateVisual();
        ViewChanged?.Invoke();

        static double Along(double at, double view, double size) => Math.Round(size <= view ? (view - size) / 2 : Math.Clamp(at, view - size, 0));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); // reçoit la souris partout
        if (document is null || source is null) return;
        dc.PushTransform(new MatrixTransform(Zoom / Dpi, 0, 0, Zoom / Dpi, origin.X / Dpi, origin.Y / Dpi));
        dc.PushTransform(new TranslateTransform(Margins, Margins));
        DocumentRenderer.DrawFinish(dc, document);
        DocumentRenderer.Draw(dc, document, source);
        dc.Pop();
        dc.Pop();
        if (frame is { } f)
        {
            Rect all = new(FromImage(new(0, 0)), FromImage(new(document.Source.Width, document.Source.Height))), kept = new(FromImage(new(f.X, f.Y)), FromImage(new(f.Right, f.Bottom)));
            dc.DrawGeometry(Shade, null, new GeometryGroup { Children = { new RectangleGeometry(all), new RectangleGeometry(kept) } }); // pair-impair : seulement autour du cadre
            dc.DrawRectangle(null, FrameEdge, kept);
            dc.DrawRectangle(null, FrameDash, kept);
        }
        foreach (var mark in marquee is { } m ? marks.Append(m) : marks)
        {
            var box = new Rect(FromImage(mark.TopLeft), FromImage(mark.BottomRight));
            dc.DrawRectangle(null, FrameEdge, box);
            dc.DrawRectangle(null, FrameDash, box);
        }
        foreach (var (a, b) in guides)
        {
            dc.DrawLine(GuideEdge, FromImage(a), FromImage(b));
            dc.DrawLine(GuideLine, FromImage(a), FromImage(b));
        }
        if (chosen?.Knob(ImageLength(KnobDistance), document.Crop) is { } knob)
        {
            var (at, center) = (FromImage(knob), FromImage(chosen.Center()));
            var stem = center - at;
            stem.Normalize();
            dc.DrawLine(HandleEdge, at, at + stem * KnobDistance);
            dc.DrawEllipse(Brushes.White, HandleEdge, at, 6, 6);
            dc.DrawEllipse(Brushes.Black, null, at, 2, 2); // se distingue des autres poignées
        }
        foreach (var h in handles) dc.DrawEllipse(Brushes.White, HandleEdge, FromImage(h), 5, 5); // blanc cerné de noir : visible sur tout fond
    }

    /// <summary>Points parcourus dans cet élément depuis le dernier message : Windows en regroupe plusieurs quand le geste est rapide.</summary>
    internal static IEnumerable<Point> Passed(UIElement on, MouseEventArgs e)
    {
        if (e.StylusDevice is { } pen) return pen.GetStylusPoints(on).Select(p => p.ToPoint());
        int count = Mouse.GetIntermediatePoints(on, trail); // du plus récent au plus ancien
        return count > 0 ? trail.Take(count).Reverse() : [e.GetPosition(on)];
    }
    static readonly Point[] trail = new Point[64];

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Place(); }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); Place(); }

    // Molette : défilement, horizontal avec Maj, zoom sous le pointeur avec Ctrl. Bouton du milieu : déplacement.
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double notches = e.Delta / 120.0; // fraction de cran sur un pavé tactile
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetZoom(Zoom * Math.Pow(1.25, notches), e.GetPosition(this));
        else Pan(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? new(notches * 48, 0) : new(0, notches * 48));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && CaptureMouse()) grabbed = e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (grabbed is not { } from) return;
        grabbed = e.GetPosition(this);
        Pan(grabbed.Value - from);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Middle) ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => grabbed = null;
}
