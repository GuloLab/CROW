using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using System.Numerics;
using Vortice.Mathematics;

namespace Crow.Record;

/// <summary>Dessine sur la carte graphique les écrans ou la fenêtre filmés dans l'image de la vidéo, couleurs HDR comprises.</summary>
sealed unsafe class Compositor : IDisposable
{
    // Mêmes règles que HdrToSdr, qui traite les images fixes : le blanc SDR devient 1, et au-delà la teinte est gardée.
    const string Shader = """
        Texture2D image : register(t0);
        SamplerState smooth : register(s0);
        cbuffer Look : register(b0) { float white; float3 shape; };
        void VS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD)
        {
            uv = float2(id & 1, id >> 1);
            pos = float4(uv.x * 2 - 1, 1 - uv.y * 2, 0, 1);
        }
        float4 PS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
        {
            float3 c = image.Sample(smooth, uv).rgb;
            if (white > 0)
            {
                c = max(c, 0) / white;
                c /= max(1, max(c.r, max(c.g, c.b)));
                c = c <= 0.0031308 ? 12.92 * c : 1.055 * pow(abs(c), 1 / 2.4) - 0.055;
            }
            return float4(c, 1);
        }
        // Marque posée par-dessus, couleurs déjà multipliées par leur opacité ; « white » est ici l'opacité de l'ensemble.
        float4 Over(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target { return image.Sample(smooth, uv) * white; }
        // Webcam : rectangle de largeur « white » pour une hauteur de 1, coins arrondis de shape.z, dont shape.xy est la part gardée de l'image.
        float4 Face(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
        {
            float2 box = float2(white, 1), p = (uv - 0.5) * box, q = abs(p) - box / 2 + shape.z;
            float outside = length(max(q, 0)) + min(max(q.x, q.y), 0) - shape.z, pixel = fwidth(p.y);
            float3 c = image.Sample(smooth, 0.5 + (uv - 0.5) * shape.xy).rgb;
            c = lerp(c, float3(0.965, 0.969, 0.976), saturate((outside + 0.014) / pixel));
            return float4(c, 1) * saturate(0.5 - outside / pixel);
        }
        // Couleurs de la vidéo, en BT.709 de 16 à 235. Laissée à Windows, la conversion change de norme avec la taille de l'image.
        float Y(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
        {
            return (16 + 219 * dot(image.Load(int3(pos.xy, 0)).rgb, float3(0.2126, 0.7152, 0.0722))) / 255;
        }
        float2 UV(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
        {
            float width, height;
            image.GetDimensions(width, height);
            float3 c = (image.Sample(smooth, uv).rgb + image.Sample(smooth, uv - float2(1 / width, 0)).rgb) / 2; // la couleur est calée sur la colonne de gauche
            float y = dot(c, float3(0.2126, 0.7152, 0.0722));
            return (128 + 224 * float2((c.b - y) / 1.8556, (c.r - y) / 1.5748)) / 255;
        }
        """;

    readonly ID3D11DeviceContext context;
    readonly ID3D11Multithread threads;
    readonly ID3D11VertexShader vertices;
    readonly ID3D11PixelShader pixels, over, round, luma, chroma;
    readonly ID3D11BlendState blend;
    readonly ID3D11SamplerState smooth;
    readonly ID3D11Buffer look;
    readonly ID3D11RenderTargetView canvasTarget;
    readonly ID3D11ShaderResourceView canvasImage;
    readonly int width, height;

    /// <summary>Dernière image dessinée, en RVB.</summary>
    internal ID3D11Texture2D Canvas { get; }

    public Compositor(ID3D11Device device, int width, int height)
    {
        (this.width, this.height) = (width, height);
        context = device.ImmediateContext;
        threads = device.QueryInterface<ID3D11Multithread>();
        using (var code = Compile("VS", "vs_4_0")) vertices = device.CreateVertexShader(code);
        using (var code = Compile("PS", "ps_4_0")) pixels = device.CreatePixelShader(code);
        using (var code = Compile("Over", "ps_4_0")) over = device.CreatePixelShader(code);
        using (var code = Compile("Face", "ps_4_0")) round = device.CreatePixelShader(code);
        blend = device.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha));
        using (var code = Compile("Y", "ps_4_0")) luma = device.CreatePixelShader(code);
        using (var code = Compile("UV", "ps_4_0")) chroma = device.CreatePixelShader(code);
        smooth = device.CreateSamplerState(new(Filter.MinMagMipLinear, TextureAddressMode.Clamp));
        look = device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
        Canvas = device.CreateTexture2D(new Texture2DDescription { Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new(1, 0), BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource });
        canvasTarget = device.CreateRenderTargetView(Canvas);
        canvasImage = device.CreateShaderResourceView(Canvas);
    }

    /// <param name="sources">Image, place dans la vidéo, et blanc SDR pour une image HDR, sinon 0. Ce qui dépasse est coupé, le reste est noir.</param>
    /// <param name="frame">Reçoit l'image, dans les couleurs de la vidéo.</param>
    /// <param name="marks">Images à poser par-dessus, avec leur opacité.</param>
    /// <param name="face">Webcam, sous les marques.</param>
    public void Draw(VideoFrame? frame, IEnumerable<(ID3D11ShaderResourceView Image, Viewport Place, float White)> sources, IEnumerable<(ID3D11ShaderResourceView Image, Viewport Place, float Opacity)>? marks = null, (ID3D11ShaderResourceView Image, Viewport Place, Vector4 Shape)? face = null)
    {
        threads.Enter(); // l'encodeur se sert du même contexte, depuis un autre fil
        try
        {
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            context.VSSetShader(vertices);
            context.PSSetSampler(0, smooth);
            context.PSSetConstantBuffer(0, look);
            context.ClearRenderTargetView(canvasTarget, new Color4(0, 0, 0, 1));
            foreach (var (image, place, white) in sources)
            {
                context.UpdateSubresource(new Vector4(white, 0, 0, 0), look);
                Pass(pixels, image, canvasTarget, place);
            }
            context.OMSetBlendState(blend);
            if (face is { } f)
            {
                context.UpdateSubresource(f.Shape, look);
                Pass(round, f.Image, canvasTarget, f.Place);
            }
            foreach (var (image, place, opacity) in marks ?? [])
            {
                context.UpdateSubresource(new Vector4(opacity, 0, 0, 0), look);
                Pass(over, image, canvasTarget, place);
            }
            context.OMSetBlendState(null);
            if (frame is not null)
            {
                Pass(luma, canvasImage, frame.Luma, new(0, 0, width, height));
                Pass(chroma, canvasImage, frame.Chroma, new(0, 0, width / 2, height / 2));
            }
            context.ClearState(); // aucune image ne reste attachée
        }
        finally { threads.Leave(); }
    }

    void Pass(ID3D11PixelShader shader, ID3D11ShaderResourceView image, ID3D11RenderTargetView target, Viewport place)
    {
        context.PSUnsetShaderResource(0); // ce qui vient d'être dessiné devient lisible
        context.OMSetRenderTargets(target);
        context.RSSetViewport(place);
        context.PSSetShader(shader);
        context.PSSetShaderResource(0, image);
        context.Draw(4, 0);
    }

    static Blob Compile(string entry, string model) => Compile(Shader, entry, model);

    internal static Blob Compile(string shader, string entry, string model)
    {
        byte[] text = Encoding.ASCII.GetBytes(shader);
        Marshal.ThrowExceptionForHR(D3DCompile(text, text.Length, null, 0, 0, entry, model, 0, 0, out nint code, out _));
        return new Blob(code);
    }

    public void Dispose() { canvasImage.Dispose(); canvasTarget.Dispose(); Canvas.Dispose(); chroma.Dispose(); luma.Dispose(); look.Dispose(); smooth.Dispose(); blend.Dispose(); over.Dispose(); round.Dispose(); pixels.Dispose(); vertices.Dispose(); threads.Dispose(); }

    [DllImport("d3dcompiler_47", CharSet = CharSet.Ansi)] // fournie par Windows
    static extern int D3DCompile(byte[] text, nint length, string? name, nint defines, nint include, string entry, string model, uint flags, uint flags2, out nint code, out nint errors);
}
