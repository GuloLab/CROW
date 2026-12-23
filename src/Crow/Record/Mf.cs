using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace Crow.Record;

/// <summary>Noms et créations de Media Foundation que Vortice ne fournit pas.</summary>
static unsafe class Mf
{
    static Mf() => MediaFactory.MFStartup(false);

    public static readonly Guid
        Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Video = new("73646976-0000-0010-8000-00AA00389B71"), H264 = new("34363248-0000-0010-8000-00AA00389B71"), Hevc = new("43564548-0000-0010-8000-00AA00389B71"), Av1 = new("31305641-0000-0010-8000-00AA00389B71"), Nv12 = new("3231564E-0000-0010-8000-00AA00389B71"),
        Audio = new("73647561-0000-0010-8000-00AA00389B71"), Aac = new("00001610-0000-0010-8000-00AA00389B71"), Pcm = new("00000001-0000-0010-8000-00AA00389B71"), Float = new("00000003-0000-0010-8000-00AA00389B71"),
        SampleBits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), SampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), BytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"), BlockSize = new("322de230-9eeb-43bd-ab7a-ff412251541d"),
        FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), Aperture = new("d7388766-18fe-48c6-a177-ee894867c8c4"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), PixelShape = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
        Range = new("c21b8ee5-b956-4071-8daf-325edf5cab11"), Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"), Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93"),
        AverageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"), KeyFrameEvery = new("c16eb52b-73a1-476f-8d62-839d6a020652"),
        BFrames = new("8d390aac-dc5c-4200-b57f-814d04babab2"), RateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423"), Quality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391"), HardwareUrl = new("2fb866ac-b078-4942-ab6c-003d05cda674");

    static readonly Guid
        UseHardware = new("a634a91c-822b-41b9-a494-4de4643612b0"), NoThrottling = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f"), D3DManager = new("ec822da2-e1e9-4b29-a0d8-563c719f5269"),
        Container = new("150ff23f-4abc-478b-ac4f-e1916fba1cca"), Fragmented = new("9ba876f1-419f-4b77-a1e0-35959d9d4004"), Ordinary = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");

    public static IMFAttributes Attributes() { Marshal.ThrowExceptionForHR(MFCreateAttributes(out nint p, 8)); return new(p); }
    public static IMFMediaType Type() { Marshal.ThrowExceptionForHR(MFCreateMediaType(out nint p)); return new(p); }
    public static IMFSample Sample() { Marshal.ThrowExceptionForHR(MFCreateSample(out nint p)); return new(p); }

    public static IMFMediaBuffer BufferOf(ID3D11Texture2D texture, int length)
    {
        Marshal.ThrowExceptionForHR(MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, texture.NativePointer, 0, 0, out nint p));
        return new(p) { CurrentLength = length };
    }

    public static IMFSinkWriter Writer(string path, bool fragmented, bool hardware, IMFDXGIDeviceManager? manager)
    {
        using var a = Attributes();
        a.Set(UseHardware, hardware ? 1u : 0u);
        a.Set(NoThrottling, 1u);
        if (manager is not null) a.Set(D3DManager, (SharpGen.Runtime.IUnknown)manager);
        a.Set(Container, fragmented ? Fragmented : Ordinary);
        return MediaFactory.MFCreateSinkWriterFromURL(path, null!, a);
    }

    /// <param name="manager">Décoder avec cette carte graphique ; sinon, avec le processeur.</param>
    public static IMFSourceReader Reader(string path, IMFDXGIDeviceManager? manager = null)
    {
        using var a = Attributes();
        if (manager is not null) { a.Set(UseHardware, 1u); a.Set(D3DManager, (SharpGen.Runtime.IUnknown)manager); }
        return MediaFactory.MFCreateSourceReaderFromURL(path, a);
    }

    [DllImport("mfplat")] static extern int MFCreateAttributes(out nint a, int n);
    [DllImport("mfplat")] static extern int MFCreateMediaType(out nint t);
    [DllImport("mfplat")] static extern int MFCreateSample(out nint s);
    [DllImport("mfplat")] static extern int MFCreateDXGISurfaceBuffer(in Guid iid, nint surface, uint sub, int bottomUp, out nint buffer);
}
