using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

record Screen(nint Handle, string Name, int X, int Y, int W, int H, uint Dpi, string Color);

// Image BGRA d'un écran, lignes contiguës.
record Frame(int W, int H, byte[] Px);

static unsafe class Capture
{
    public static List<Screen> Screens()
    {
        var list = new List<Screen>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
            using (adapter)
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    using (output)
                    {
                        var d = output.Description;
                        using var o6 = output.QueryInterfaceOrNull<IDXGIOutput6>();
                        var r = d.DesktopCoordinates;
                        N.GetDpiForMonitor(d.Monitor, 0, out uint dpi, out _);
                        list.Add(new(d.Monitor, d.DeviceName, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, dpi, o6?.Description1.ColorSpace.ToString() ?? "?"));
                    }
        return list;
    }

    public static Frame BitBlt(int x, int y, int w, int h)
    {
        nint screen = N.GetDC(0), mem = N.CreateCompatibleDC(screen);
        var bi = new N.BITMAPINFO { size = 40, width = w, height = -h, planes = 1, bits = 32 };
        nint dib = N.CreateDIBSection(mem, ref bi, 0, out nint bits, 0, 0), old = N.SelectObject(mem, dib);
        bool ok = N.BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020);
        N.GdiFlush();
        var px = new byte[w * h * 4];
        Marshal.Copy(bits, px, 0, px.Length);
        N.SelectObject(mem, old); N.DeleteObject(dib); N.DeleteDC(mem); N.ReleaseDC(0, screen);
        return ok ? new(w, h, px) : throw new InvalidOperationException("BitBlt");
    }

    static ID3D11Device? device;
    static IDirect3DDevice? winrtDevice;

    public static void ResetWgc() { winrtDevice?.Dispose(); winrtDevice = null; device?.Dispose(); device = null; }

    static void EnsureDevice()
    {
        if (device != null) return;
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, null!, out device).CheckError();
        using (var mt = device!.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        Marshal.ThrowExceptionForHR(N.CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out nint p));
        winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(p);
        Marshal.Release(p);
    }

    public static IDirect3DDevice Device { get { lock (typeof(Capture)) EnsureDevice(); return winrtDevice!; } }

    public static GraphicsCaptureItem ItemFor(nint handle, bool window = false)
    {
        Guid interopId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), itemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        N.WindowsCreateString(cls, cls.Length, out nint hs);
        int hr = N.RoGetActivationFactory(hs, ref interopId, out nint f);
        N.WindowsDeleteString(hs);
        Marshal.ThrowExceptionForHR(hr);
        nint item;
        // IUnknown (0-2), CreateForWindow (3), CreateForMonitor (4)
        hr = ((delegate* unmanaged<nint, nint, Guid*, nint*, int>)(*(void***)f)[window ? 3 : 4])(f, handle, &itemId, &item);
        Marshal.Release(f);
        Marshal.ThrowExceptionForHR(hr);
        try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(item); } finally { Marshal.Release(item); }
    }

    // Prépare le périphérique, et la session sans la démarrer : aucune image n'est prise.
    public static void Prepare(List<Screen> screens, bool session)
    {
        EnsureDevice();
        if (!session) return;
        Parallel.ForEach(screens, s =>
        {
            var item = ItemFor(s.Handle);
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice!, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            using var ses = pool.CreateCaptureSession(item);
            ses.IsCursorCaptureEnabled = false;
        });
    }

    public static Frame Wgc(Screen s) => Wgc(s, DirectXPixelFormat.B8G8R8A8UIntNormalized, 4);

    // bpp : 4 en BGRA 8 bits, 8 en RGBA 16 bits flottants
    public static Frame Wgc(Screen s, DirectXPixelFormat format, int bpp)
    {
        lock (typeof(Capture)) EnsureDevice();
        var item = ItemFor(s.Handle);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice!, format, 1, item.Size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        try { session.IsBorderRequired = false; } catch (Exception) { }
        using var got = new ManualResetEventSlim();
        pool.FrameArrived += (_, _) => got.Set();
        session.StartCapture();
        Direct3D11CaptureFrame? frame = null;
        for (int i = 0; i < 20 && (frame = pool.TryGetNextFrame()) == null; i++) { got.Wait(100); got.Reset(); }
        if (frame == null) throw new TimeoutException("WGC : aucune image en 2 s sur " + s.Name);
        using (frame) return Read(frame, s.W, s.H, bpp);
    }

    public static Frame Read(Direct3D11CaptureFrame frame, int maxW, int maxH, int bpp = 4)
    {
        {
            Guid access = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), texId = typeof(ID3D11Texture2D).GUID;
            nint surf = MarshalInterface<IDirect3DSurface>.FromManaged(frame.Surface), acc, tex;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surf, in access, out acc));
            int hr = ((delegate* unmanaged<nint, Guid*, nint*, int>)(*(void***)acc)[3])(acc, &texId, &tex);
            Marshal.Release(acc); Marshal.Release(surf);
            Marshal.ThrowExceptionForHR(hr);
            using var src = new ID3D11Texture2D(tex);
            var desc = src.Description;
            desc.Usage = ResourceUsage.Staging; desc.BindFlags = 0; desc.CPUAccessFlags = CpuAccessFlags.Read; desc.MiscFlags = 0;
            using var staging = device!.CreateTexture2D(desc);
            int w = Math.Min(maxW, frame.ContentSize.Width), h = Math.Min(maxH, frame.ContentSize.Height);
            var px = new byte[w * h * bpp];
            var ctx = device.ImmediateContext;
            ctx.CopyResource(staging, src);
            var map = ctx.Map(staging, 0, MapMode.Read);
            for (int y = 0; y < h; y++) Marshal.Copy(map.DataPointer + (nint)(y * map.RowPitch), px, y * w * bpp, w * bpp);
            ctx.Unmap(staging, 0);
            return new(w, h, px);
        }
    }

    public static Frame[] All(List<Screen> screens, bool wgc)
    {
        var r = new Frame[screens.Count];
        Parallel.For(0, r.Length, i => r[i] = wgc ? Wgc(screens[i]) : BitBlt(screens[i].X, screens[i].Y, screens[i].W, screens[i].H));
        return r;
    }
}

static class N
{
    [StructLayout(LayoutKind.Sequential)] public struct BITMAPINFO { public int size, width, height; public short planes, bits; public int comp, img, xp, yp, used, imp, colors; }
    // PROCESS_MEMORY_COUNTERS_EX2
    [StructLayout(LayoutKind.Sequential)] public struct PMC2 { public uint cb, faults; public nuint peakWs, ws, qpp, qp, qpnp, qnp, pagefile, peakPagefile, PrivateUsage, PrivateWorkingSet; public ulong shared; }
    [DllImport("kernel32", EntryPoint = "K32GetProcessMemoryInfo")] public static extern bool GetProcessMemoryInfo(nint h, out PMC2 m, int cb);
    [DllImport("user32")] public static extern nint GetDC(nint h);
    [DllImport("user32")] public static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] public static extern nint CreateDIBSection(nint dc, ref BITMAPINFO bi, uint usage, out nint bits, nint sec, uint off);
    [DllImport("gdi32")] public static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32")] public static extern bool DeleteObject(nint o);
    [DllImport("gdi32")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] public static extern bool GdiFlush();
    [DllImport("gdi32")] public static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("gdi32")] public static extern bool BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint rop);
    [DllImport("gdi32")] public static extern int SetDIBitsToDevice(nint dc, int x, int y, uint w, uint h, int sx, int sy, uint start, uint lines, byte[] bits, ref BITMAPINFO bi, uint usage);
    [DllImport("shcore")] public static extern int GetDpiForMonitor(nint m, int type, out uint x, out uint y);
    [DllImport("user32")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32")] public static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32")] public static extern nint SetWindowLongPtr(nint h, int i, nint v);
    [DllImport("user32")] public static extern nint GetWindowLongPtr(nint h, int i);
    [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(nint h, int attr, ref int v, int size);
    [DllImport("d3d11")] public static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint dev);
    [DllImport("combase", CharSet = CharSet.Unicode)] public static extern int WindowsCreateString(string s, int len, out nint hs);
    [DllImport("combase")] public static extern int WindowsDeleteString(nint hs);
    [DllImport("combase")] public static extern int RoGetActivationFactory(nint hs, ref Guid iid, out nint f);
}
