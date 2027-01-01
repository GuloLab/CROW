using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Crow.Capture;
using Crow.Overlay;
using Crow.Resources;
using Crow.Shell;
using Xunit;

namespace Crow.Tests;

/// <summary>Messages, question avant une page qui défile et sa barre. Construits, jamais montrés.</summary>
public sealed class DialogTests
{
    static void Sta(Action check)
    {
        Exception? failure = null;
        var t = new Thread(() => { try { check(); } catch (Exception e) { failure = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (failure is not null) throw new InvalidOperationException(failure.ToString(), failure);
    }

    static IEnumerable<Button> Buttons(object content) => content switch
    {
        Button b => [b],
        Panel p => p.Children.Cast<object>().SelectMany(Buttons),
        _ => [],
    };

    static string? Name(Func<Button, bool> which, Window w) => Buttons(w.Content).Where(which).Select(b => (string)b.Content).SingleOrDefault();

    [Fact]
    public void Enter_gives_the_proposed_answer_and_escape_always_says_no() => Sta(() =>
    {
        var careful = new Dialog("t", "Supprimer ?", question: true);
        Assert.Equal((Strings.No, Strings.No), (Name(b => b.IsDefault, careful), Name(b => b.IsCancel, careful)));
        var harmless = new Dialog("t", "Rouvrir ?", question: true, yes: true);
        Assert.Equal((Strings.Yes, Strings.No), (Name(b => b.IsDefault, harmless), Name(b => b.IsCancel, harmless)));
        var message = new Dialog("t", "Voilà.", question: false);
        Assert.Equal((Strings.Ok, Strings.Ok), (Name(b => b.IsDefault, message), Name(b => b.IsCancel, message)));
    });

    [Fact]
    public void Scrolling_by_hand_or_not_is_asked_first() => Sta(() =>
    {
        foreach (var (index, hand) in new[] { (0, false), (1, true) })
        {
            var window = new ScrollChoice(byHand: false);
            new WindowInteropHelper(window).EnsureHandle(); // sans fenêtre de Windows, Close ne dit rien
            Buttons(window.Content).ElementAt(index).RaiseEvent(new(ButtonBase.ClickEvent));
            Assert.Equal(hand, window.Answer.Result);
        }
        var closed = new ScrollChoice(byHand: true);
        new WindowInteropHelper(closed).EnsureHandle();
        closed.Close();
        Assert.Null(closed.Answer.Result);
    });

    /// <summary>La touche est réservée par Windows, qui prévient la barre : l'essai n'appuie sur rien.</summary>
    [Fact]
    public void Enter_ends_the_scrolling() => Sta(() =>
    {
        var page = BitmapSource.Create(40, 40, 96, 96, PixelFormats.Bgr32, null, new byte[40 * 40 * 4], 160);
        page.Freeze();
        var capture = new ScrollCapture(page, () => page, _ => true) { Auto = false, Pause = 4 };
        var running = Task.Run(capture.Run);
        var bar = new Overlay.ScrollBar(capture, Displays.All()[0], () => { });
        nint handle = new WindowInteropHelper(bar).EnsureHandle();
        Assert.False(running.Wait(200));
        SendMessage(handle, 0x0312, 1, 0); // WM_HOTKEY
        Assert.True(running.Wait(5000));
        Assert.Equal(ScrollEnd.Stopped, running.Result.End);
        bar.Close();
    });

    [DllImport("user32.dll")] static extern nint SendMessage(nint window, int message, nint w, nint l);
}
