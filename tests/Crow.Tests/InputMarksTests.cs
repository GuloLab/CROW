using Crow.Capture;
using Crow.Record;
#if WINDOWS
using Vortice.Direct3D11;
#endif
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Xunit;
using static Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY;

namespace Crow.Tests;

/// <summary>OVL-06 et OVL-07, avec une souris et un clavier simulés.</summary>
public sealed class InputMarksTests
{
    readonly HashSet<VIRTUAL_KEY> down = [], pressed = [], asked = [];
    readonly InputMarks marks;
    (int X, int Y) mouse;
    int frame;

    public InputMarksTests() => marks = new(clicks: true, keys: true, new(k => { asked.Add(k); return (down.Contains(k), pressed.Remove(k)); }, () => mouse), own: Crow.Shell.Settings.DefaultPause);

    [Fact]
    public void The_pause_hotkey_is_not_in_the_video()
    {
        Next([]);
        Next([VK_CONTROL, VK_SHIFT]);
        Assert.Null(Next([VK_CONTROL, VK_SHIFT, VK_F8]));
        Next([]);
        Next([VK_CONTROL]);
        Assert.NotNull(Next([VK_CONTROL, VK_F8])); // un autre raccourci avec la même touche se voit
    }

    TimeSpan Now => TimeSpan.FromSeconds(frame / 60.0);

    /// <summary>Passe à l'image suivante, ces touches étant enfoncées.</summary>
    string? Next(VIRTUAL_KEY[] keys, bool typing = true, bool resumed = false, bool inside = true)
    {
        down.Clear();
        down.UnionWith(keys);
        frame++;
        marks.Read(Now, inside ? mouse : null, typing, resumed || frame == 1);
        return marks.Keys(Now)?.Text;
    }

    void Wait(double seconds) { for (int i = 0; i < seconds * 60; i++) Next([]); }

    [Fact]
    public void Typed_text_is_never_read()
    {
        Next([]);
        foreach (var key in new[] { VK_A, VK_7, VK_SPACE, VK_OEM_2, VK_NUMPAD3, VK_RETURN }) { Assert.Null(Next([key])); Assert.Null(Next([VK_SHIFT, key])); }
        Assert.DoesNotContain(VK_A, asked); // pas même demandé à Windows
        Assert.Null(Next([VK_CONTROL, VK_MENU, VK_RMENU, VK_0])); // AltGr+0 : @
        Assert.Null(Next([VK_CONTROL, VK_LMENU, VK_MENU])); // Ctrl+Alt à la place d'AltGr
        Assert.Null(Next([VK_CONTROL, VK_LMENU, VK_MENU, VK_0]));
        Next([VK_LMENU]);
        Assert.Null(Next([VK_LMENU, VK_NUMPAD1])); // Alt+0169 : ©
        Next([]);
        Next([VK_S]); // dernière lettre d'un mot, pas encore relâchée
        Assert.Null(Next([VK_S, VK_CONTROL]));
        Assert.Null(Next([VK_S, VK_CONTROL]));
        Assert.Null(Next([VK_CONTROL]));
        Assert.NotNull(Next([VK_CONTROL, VK_S])); // pressée cette fois après Ctrl
    }

    [Fact]
    public void Shortcuts_are_shown_then_fade()
    {
        Next([]);
        Next([VK_CONTROL]);
        Assert.Equal("Ctrl+C", Next([VK_CONTROL, VK_C]));
        for (int i = 0; i < 180; i++) Assert.Equal("Ctrl+C", Next([VK_CONTROL, VK_C])); // gardée enfoncée : une fois, et tant qu'elle l'est
        Next([VK_CONTROL]);
        Assert.Equal("Ctrl+C  ×2", Next([VK_CONTROL, VK_C]));
        Wait(1.2);
        Assert.InRange(marks.Keys(Now)!.Value.Opacity, 0.1, 0.9);
        Wait(0.2);
        Assert.Null(marks.Keys(Now));
        Assert.Equal("F5", Next([VK_F5]));
        Next([VK_CONTROL]);
        Assert.Equal("Ctrl+←", Next([VK_CONTROL, VK_LEFT]));
        Assert.Equal("Ctrl+1", Next([VK_CONTROL, VK_1]));
        Next([VK_SHIFT, VK_CONTROL]);
        Assert.EndsWith("+Z", Next([VK_SHIFT, VK_CONTROL, VK_Z]));
    }

    [Fact]
    public void Keys_for_another_window_or_during_a_pause_are_ignored()
    {
        Next([]);
        Next([VK_CONTROL], typing: false);
        asked.Clear();
        Assert.Null(Next([VK_CONTROL, VK_V], typing: false));
        Assert.DoesNotContain(VK_V, asked);
        Assert.Null(Next([VK_CONTROL, VK_V])); // enfoncée avant le retour à la fenêtre
        Assert.Null(Next([VK_F1], resumed: true)); // enfoncée pendant la pause
        pressed.Add(VK_LBUTTON);
        Next([], resumed: true);
        Assert.Empty(marks.Clicks(Now));
    }

    [Fact]
    public void Clicks_follow_the_button()
    {
        mouse = (50, 60);
        Next([]);
        Next([VK_LBUTTON]);
        mouse = (80, 60);
        Next([VK_LBUTTON]);
        Assert.Equal(new(true, 80, 60, 1, 1), Assert.Single(marks.Clicks(Now)));
        Next([]);
        mouse = (500, 500);
        for (int i = 0; i < 10; i++) Next([]);
        var fading = Assert.Single(marks.Clicks(Now));
        Assert.Equal((80d, 60d), (fading.X, fading.Y)); // reste où le bouton a été relâché
        Assert.InRange(fading.Opacity, 0.3, 0.7);
        Wait(0.3);
        Assert.Empty(marks.Clicks(Now));

        pressed.Add(VK_RBUTTON); // plus court qu'une image
        Next([]);
        Assert.Equal(new(false, 500, 500, 1, 1), Assert.Single(marks.Clicks(Now)));
        Wait(0.4);
        Next([VK_LBUTTON], inside: false); // enfoncé ailleurs, puis glissé jusqu'ici
        Next([VK_LBUTTON]);
        Assert.Empty(marks.Clicks(Now));
    }

    [Fact]
    public void Marks_stay_on_the_filmed_pointer()
    {
        foreach (var (time, x) in new[] { (1000, 0), (2000, 100), (3000, 100), (4000, 300) }) { mouse = (x, 7); marks.Follow(time); }
        Assert.Equal([0, 0, 50, 100, 200, 300], new[] { 500L, 1000, 1500, 2500, 3500, 9000 }.Select(t => marks.PointerAt(t).X));
        marks.Follow(TimeSpan.TicksPerSecond * 2); // les anciens instants sont oubliés
        Assert.Equal(300, marks.PointerAt(0).X);
    }

#if WINDOWS
    /// <summary>Couleurs relues dans l'image composée : disque au clic, étiquette en bas, le reste intact.</summary>
    [Fact]
    public unsafe void Marks_are_drawn_over_the_picture()
    {
        const int W = 640, H = 360;
        var device = ScreenCapturer.NewDevice(DeviceCreationFlags.BgraSupport).Item1;
        using var d = device;
        using var compositor = new Compositor(device, W, H);
        using var painter = new MarkPainter(device, W, H, 1);
        mouse = (200, 100);
        Next([]);
        Next([VK_CONTROL]);
        Next([VK_CONTROL, VK_C, VK_LBUTTON]);
        compositor.Draw(null, [], painter.Draw(marks, Now, mouse, new(100, 50, 400, 200), 0.5)); // filmé deux fois plus grand, et décalé
        using var copy = device.CreateTexture2D(compositor.Canvas.Description with { Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Read });
        device.ImmediateContext.CopyResource(copy, compositor.Canvas);
        var map = device.ImmediateContext.Map(copy, 0, MapMode.Read);
        uint At(int x, int y) => ((uint*)(map.DataPointer + y * (nint)map.RowPitch))[x] & 0xFFFFFF;
        uint center = At(200, 100), label = Enumerable.Range(0, 60).Select(i => At(W / 2 - 30 + i, H - 40)).Max();
        var (far, corner) = (At(250, 100), At(2, H - 2));
        device.ImmediateContext.Unmap(copy, 0);
        Assert.InRange(center >> 16, 145u, 160u); // ambre à 60 % sur du noir
        Assert.InRange(center & 0xFF, 0u, 5u);
        Assert.True((label >> 16) > 100, $"{label:X6}");
        Assert.Equal((0u, 0u), (far, corner));
    }
#endif
}
