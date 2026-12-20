using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Crow.Capture;
using Crow.Record;
using Crow.Resources;
using Crow.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Crow.Overlay;

/// <summary>Montre la webcam là où elle est dans la vidéo, dès le compte à rebours. Elle-même n'est pas filmée, et les clics la traversent.</summary>
sealed class WebcamPreview : IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly HwndSource source;
    readonly ImageBrush face = new() { Stretch = Stretch.UniformToFill, RelativeTransform = new ScaleTransform(-1, 1, 0.5, 0.5) }; // comme dans un miroir ; la vidéo, elle, est à l'endroit
    WriteableBitmap? image;
    PixelRect place;
    int seen;

    public WebcamPreview(Webcam camera, WebcamLook look, RecordTarget target)
    {
        var shape = new Border { Background = Mark.Ink, Child = new Border { Background = face, BorderBrush = Mark.Plume, BorderThickness = new(2) } };
        source = new HwndSource(new HwndSourceParameters(Strings.Webcam, 1, 1)
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = (int)(WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW),
            UsesPerPixelOpacity = true,
        })
        { RootVisual = shape };
        shape.SizeChanged += (_, e) => shape.CornerRadius = ((Border)shape.Child).CornerRadius = new(e.NewSize.Height * look.Radius);
        if (!PInvoke.SetWindowDisplayAffinity((HWND)source.Handle, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE)) { Log.Info("Aperçu de la webcam refusé : il serait filmé"); return; }
        void Follow()
        {
            if (camera.IsClosed) { Dispose(); return; } // vidéo finie
            var content = target.Window == 0 ? target.Zone : WindowSnapshot.Bounds((HWND)target.Window);
            if (!content.IsEmpty && look.PlaceIn(content) is var now && now != place)
                PInvoke.SetWindowPos((HWND)source.Handle, (HWND)(nint)(-1), now.X, now.Y, now.Width, now.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
            else now = place;
            place = now;
            camera.Read(ref seen, (pixels, w, h) =>
            {
                if (w == 0) { face.ImageSource = image = null; return; }
                if (image?.PixelWidth != w || image.PixelHeight != h) face.ImageSource = image = new(w, h, 96, 96, PixelFormats.Bgr32, null);
                image.WritePixels(new(0, 0, w, h), pixels, w * 4, 0);
            });
        }
        timer.Tick += (_, _) => Follow();
        Follow();
        timer.Start();
    }

    public void Dispose()
    {
        timer.Stop();
        source.Dispose();
    }
}
