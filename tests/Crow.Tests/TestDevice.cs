using Crow.Capture;
using Vortice.Direct3D11;

namespace Crow.Tests;

/// <summary>Carte graphique des essais.</summary>
static class TestDevice
{
    /// <summary>À libérer par l'essai. L'enveloppe WinRT l'est ici : oubliée, elle retient la carte jusqu'au ramasse-miettes, parfois après l'essai du PDF (<see cref="SchemaTests.PdfTests"/>).</summary>
    public static ID3D11Device New(DeviceCreationFlags flags)
    {
        var (device, winrt) = ScreenCapturer.NewDevice(flags);
        winrt.Dispose();
        return device;
    }
}
