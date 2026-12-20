using System.Numerics;
using Crow.Capture;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Crow.Record;

public enum WebcamCorner { BottomRight, BottomLeft, TopRight, TopLeft }

public enum WebcamSize { Small, Medium, Large }

/// <summary>Place, taille et forme de la webcam dans la vidéo (OVL-05).</summary>
public sealed record WebcamLook(WebcamCorner Corner = WebcamCorner.BottomRight, WebcamSize Size = WebcamSize.Medium, bool Round = true)
{
    /// <summary>Largeur pour une hauteur de 1.</summary>
    public double Aspect => Round ? 1 : 16 / 9.0;

    /// <summary>Arrondi des coins, pour une hauteur de 1.</summary>
    public double Radius => Round ? 0.5 : 0.08;

    /// <summary>Place dans ce qui est filmé, aux mêmes coordonnées.</summary>
    public PixelRect PlaceIn(PixelRect content)
    {
        double side = Math.Min(content.Width, content.Height), height = side * Size switch { WebcamSize.Small => 0.2, WebcamSize.Medium => 0.28, _ => 0.4 };
        height = Math.Min(height, content.Width * 0.45 / Aspect);
        int w = (int)Math.Round(height * Aspect), h = (int)Math.Round(height), margin = (int)Math.Round(side * 0.03);
        return new(Corner is WebcamCorner.BottomLeft or WebcamCorner.TopLeft ? content.X + margin : content.Right - margin - w,
            Corner is WebcamCorner.TopLeft or WebcamCorner.TopRight ? content.Y + margin : content.Bottom - margin - h, w, h);
    }

    /// <summary>Part de l'image de la webcam gardée en largeur et en hauteur : elle remplit la forme, sans être déformée.</summary>
    public (double X, double Y) Kept(int width, int height)
    {
        double aspect = (double)width / height;
        return aspect > Aspect ? (Aspect / aspect, 1) : (1, aspect / Aspect);
    }
}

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
