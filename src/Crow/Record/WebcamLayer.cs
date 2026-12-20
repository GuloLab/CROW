using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Crow.Record;

/// <summary>Image de la webcam sur la carte graphique.</summary>
sealed unsafe class WebcamLayer(ID3D11Device device, Webcam camera, WebcamLook look) : IDisposable
{
    ID3D11Texture2D? texture;
    int seen, width, height;

    ID3D11ShaderResourceView? image;

    /// <returns>Image et forme, pour <see cref="Compositor"/> ; null tant que la webcam ne donne rien.</returns>
    public (ID3D11ShaderResourceView Image, Vector4 Shape)? Now()
    {
        camera.Read(ref seen, (pixels, w, h) =>
        {
            if ((w, h) != (width, height))
            {
                Dispose();
                (width, height) = (w, h);
                if (w == 0) return;
                // Plusieurs tailles de l'image : réduite d'un coup, elle scintillerait.
                texture = device.CreateTexture2D(new Texture2DDescription { Width = (uint)w, Height = (uint)h, MipLevels = 0, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips });
                image = device.CreateShaderResourceView(texture);
            }
            if (texture is null) return;
            fixed (byte* p = pixels) device.ImmediateContext.UpdateSubresource(texture, 0, null, (nint)p, (uint)w * 4, 0);
            device.ImmediateContext.GenerateMips(image!);
        });
        if (image is null) return null;
        var (x, y) = look.Kept(width, height);
        return (image, new((float)look.Aspect, (float)x, (float)y, (float)look.Radius));
    }

    public void Dispose()
    {
        image?.Dispose();
        texture?.Dispose();
        (image, texture, width, height) = (null, null, 0, 0);
    }
}
