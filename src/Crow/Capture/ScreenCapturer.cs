using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Crow.Shell;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using WinRT;

namespace Crow.Capture;

/// <summary>Fige les écrans par Windows.Graphics.Capture, avec BitBlt en repli. Garde le périphérique graphique et les écrans ouverts entre deux captures.</summary>
public sealed unsafe class ScreenCapturer : IDisposable
{
    static readonly TimeSpan FirstFrame = TimeSpan.FromSeconds(1);
    readonly Lock gate = new();
    ID3D11Device? device;
    IDirect3DDevice? winrtDevice;
    readonly ConcurrentDictionary<(nint, PixelRect), GraphicsCaptureItem> items = []; // les obtenir prend environ 35 ms (NFR-01)

    /// <summary>Crée le périphérique et prépare une session par écran, sans prendre d'image : le premier appui en est raccourci (P-02).</summary>
    public void Prepare()
    {
        lock (gate)
        {
            EnsureDevice();
            Parallel.ForEach(Displays.All(), d =>
            {
                var item = items.GetOrAdd(KeyOf(d), _ => ItemFor(d.Handle));
                using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice!, d.IsHdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
                using var session = pool.CreateCaptureSession(item);
            });
        }
    }

    /// <summary>Fige tous les écrans. Peut être appelé de tout fil ; bloque jusqu'à la dernière image.</summary>
    /// <exception cref="Win32Exception">Windows refuse toute capture, par exemple session verrouillée.</exception>
    /// <param name="forDisplay">Prépare aussi les images du sélecteur, chaque écran sans attendre les autres.</param>
    public FrozenDesktop Freeze(bool forDisplay = false) => Freeze(Displays.All(), forDisplay);

    /// <summary>Un écran débranché depuis sa lecture est absent du résultat.</summary>
    public FrozenDesktop Freeze(IReadOnlyList<Display> displays, bool forDisplay = false)
    {
        lock (gate)
        {
            Exception? graphics = null;
            try { EnsureDevice(); }
            catch (Exception e) { graphics = e; Log.Error("Périphérique graphique", e); }

            foreach (var gone in items.Keys.Except(displays.Select(KeyOf))) items.TryRemove(gone, out _);
            var frozen = new FrozenScreen?[displays.Count];
            var errors = new Exception?[displays.Count];
            Parallel.For(0, frozen.Length, i =>
            {
                try { frozen[i] = Freeze(displays[i], useWgc: graphics is null); if (forDisplay) frozen[i]?.PrepareImages(); }
                catch (Exception e) { errors[i] = e; Log.Error($"Capture de l'écran {i + 1} sur {frozen.Length}", e); }
            });
            device?.ImmediateContext.Flush(); // sans quoi les textures libérées restent en mémoire jusqu'à la capture suivante

            FrozenScreen[] kept = [.. frozen.OfType<FrozenScreen>()];
            return kept.Length > 0 ? new(kept) : throw errors.FirstOrDefault(e => e is not null) ?? new Win32Exception(unchecked((int)0x80004005), "Aucun écran.");
        }
    }

    /// <summary>Une fenêtre seule et entière, même recouverte (CAP-17). Ses coins arrondis restent transparents.</summary>
    public System.Windows.Media.Imaging.BitmapSource Shoot(nint window)
    {
        lock (gate)
        {
            EnsureDevice();
            var item = ItemFor(window, window: true);
            // 8 bits même sur un écran HDR : seul un contenu HDR dans la fenêtre y perdrait ses hautes lumières.
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            using var session = pool.CreateCaptureSession(item);
            (session.IsCursorCaptureEnabled, session.IsBorderRequired) = (false, false);
            using var arrived = new SemaphoreSlim(0);
            pool.FrameArrived += (_, _) => { try { arrived.Release(); } catch (ObjectDisposedException) { } };
            session.StartCapture();
            if (!arrived.Wait(FirstFrame)) throw new TimeoutException();
            using var frame = pool.TryGetNextFrame() ?? throw new TimeoutException();
            using var texture = TextureOf(frame.Surface);
            var copy = texture.Description;
            (copy.Usage, copy.BindFlags, copy.CPUAccessFlags, copy.MiscFlags) = (ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None);
            using var staging = device!.CreateTexture2D(copy);
            device.ImmediateContext.CopyResource(staging, texture);
            var map = device.ImmediateContext.Map(staging, 0, MapMode.Read);
            try
            {
                int width = Math.Min(frame.ContentSize.Width, (int)copy.Width), height = Math.Min(frame.ContentSize.Height, (int)copy.Height);
                var image = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, map.DataPointer, checked((int)map.RowPitch * height), (int)map.RowPitch);
                var straight = new System.Windows.Media.Imaging.FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                straight.Freeze();
                return straight;
            }
            finally { device.ImmediateContext.Unmap(staging, 0); }
        }
    }

    /// <summary>Cette zone telle qu'elle est maintenant.</summary>
    public System.Windows.Media.Imaging.BitmapSource Shoot(PixelRect zone)
    {
        using var now = Freeze([.. Displays.All().Where(d => !d.Bounds.Intersect(zone).IsEmpty)]);
        return now.Crop(zone);
    }

    /// <returns>null si l'écran a été débranché ou modifié entre-temps.</returns>
    FrozenScreen? Freeze(Display display, bool useWgc)
    {
        var screen = new FrozenScreen(display);
        try
        {
            if (useWgc)
                try { Wgc(screen); return screen; }
                catch (Exception e) { Log.Error("Capture WGC, repli sur BitBlt", e); }
            if (!Displays.IsCurrent(display)) { screen.Dispose(); return null; }
            BitBlt(screen);
            return screen;
        }
        catch { screen.Dispose(); throw; }
    }

    void EnsureDevice()
    {
        if (device is not null && device.DeviceRemovedReason.Success) return;
        DropDevice(); // pilote mis à jour ou carte réinitialisée
        (device, winrtDevice) = NewDevice();
    }

    /// <summary>Périphérique graphique utilisable de plusieurs fils, et le même pour WGC.</summary>
    internal static (ID3D11Device, IDirect3DDevice) NewDevice(DeviceCreationFlags more = 0)
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | more, null!, out ID3D11Device? device).CheckError();
        using (var threads = device!.QueryInterface<ID3D11Multithread>()) threads.SetMultithreadProtected(true);
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out nint abi));
        try { return (device, MarshalInterface<IDirect3DDevice>.FromAbi(abi)); } finally { Marshal.Release(abi); }
    }

    void DropDevice()
    {
        winrtDevice?.Dispose(); winrtDevice = null;
        Trim();
        device?.Dispose(); device = null;
    }

    // Sans cela, le pilote garde environ 80 Mo de tampons, même après l'abandon du périphérique (NFR-02).
    void Trim()
    {
        if (device is null) return;
        device.ImmediateContext.ClearState();
        device.ImmediateContext.Flush();
        using var dxgi = device.QueryInterface<IDXGIDevice3>();
        dxgi.Trim();
    }

    static (nint, PixelRect) KeyOf(Display d) => (d.Handle, d.Bounds);

    void Wgc(FrozenScreen screen)
    {
        var key = KeyOf(screen.Display);
        if (items.TryGetValue(key, out var known))
            try { Wgc(screen, known); return; }
            catch (Exception e) { items.TryRemove(key, out _); Log.Error("Écran gardé devenu inutilisable, redemandé", e); }
        var item = ItemFor(screen.Display.Handle);
        Wgc(screen, item);
        items[key] = item;
    }

    void Wgc(FrozenScreen screen, GraphicsCaptureItem item)
    {
        var (bounds, hdr) = (screen.Display.Bounds, screen.Display.IsHdr);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice!, hdr ? DirectXPixelFormat.R16G16B16A16Float : DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        session.IsBorderRequired = false;
        using var arrived = new SemaphoreSlim(0);
        pool.FrameArrived += (_, _) => { try { arrived.Release(); } catch (ObjectDisposedException) { } };
        session.StartCapture();
        if (!arrived.Wait(FirstFrame)) throw new TimeoutException();
        using var frame = pool.TryGetNextFrame() ?? throw new TimeoutException();
        if (frame.ContentSize.Width != bounds.Width || frame.ContentSize.Height != bounds.Height) throw new InvalidOperationException("Taille d'écran modifiée.");

        using var texture = TextureOf(frame.Surface);
        var copy = texture.Description;
        (copy.Usage, copy.BindFlags, copy.CPUAccessFlags, copy.MiscFlags) = (ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None);
        using var staging = device!.CreateTexture2D(copy);
        var context = device.ImmediateContext;
        context.CopyResource(staging, texture);
        var map = context.Map(staging, 0, MapMode.Read);
        try
        {
            if (hdr)
            {
                var convert = new HdrToSdr(screen.Display.SdrWhite);
                Parallel.For(0, bounds.Height, y => convert.Convert(new((byte*)map.DataPointer + y * (nint)map.RowPitch, bounds.Width * 4), screen.Row(y)));
            }
            else
                for (int y = 0; y < bounds.Height; y++)
                    new Span<uint>((byte*)map.DataPointer + y * (nint)map.RowPitch, bounds.Width).CopyTo(screen.Row(y));
        }
        finally { context.Unmap(staging, 0); }
    }

    // Copie simple du bureau : couleurs exactes en SDR, contenu HDR délavé (P-03).
    internal static void BitBlt(FrozenScreen screen)
    {
        var bounds = screen.Display.Bounds;
        var header = new BITMAPINFO { bmiHeader = new() { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = bounds.Width, biHeight = -bounds.Height, biPlanes = 1, biBitCount = 32 } };
        HDC desktop = PInvoke.GetDC(default), memory = PInvoke.CreateCompatibleDC(desktop);
        void* bits;
        HBITMAP bitmap = PInvoke.CreateDIBSection(memory, &header, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);
        HGDIOBJ old = PInvoke.SelectObject(memory, (HGDIOBJ)bitmap);
        try
        {
            if (bitmap.IsNull || !PInvoke.BitBlt(memory, 0, 0, bounds.Width, bounds.Height, desktop, bounds.X, bounds.Y, ROP_CODE.SRCCOPY)) throw new Win32Exception();
            PInvoke.GdiFlush();
            for (int y = 0; y < bounds.Height; y++) new Span<uint>((uint*)bits + (nint)y * bounds.Width, bounds.Width).CopyTo(screen.Row(y));
        }
        finally
        {
            PInvoke.SelectObject(memory, old);
            PInvoke.DeleteObject((HGDIOBJ)bitmap);
            PInvoke.DeleteDC(memory);
            PInvoke.ReleaseDC(default, desktop);
        }
    }

    /// <param name="window">La poignée est celle d'une fenêtre, et non d'un écran.</param>
    internal static GraphicsCaptureItem ItemFor(nint handle, bool window = false)
    {
        var (interop, iid) = (GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>(), new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"));
        nint abi = window ? interop.CreateForWindow(handle, iid) : interop.CreateForMonitor(handle, iid);
        try { return GraphicsCaptureItem.FromAbi(abi); } finally { Marshal.Release(abi); }
    }

    internal static ID3D11Texture2D TextureOf(IDirect3DSurface surface) => new(surface.As<IDirect3DDxgiInterfaceAccess>().GetInterface(typeof(ID3D11Texture2D).GUID));

    /// <summary>Rend la mémoire graphique et garde le périphérique : le recréer ralentirait la capture suivante d'environ 18 ms.</summary>
    public void Release()
    {
        lock (gate) Trim();
    }

    public void Dispose()
    {
        lock (gate) { items.Clear(); DropDevice(); }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, in Guid iid);
        nint CreateForMonitor(nint monitor, in Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface(in Guid iid);
    }

    [DllImport("d3d11")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
}
