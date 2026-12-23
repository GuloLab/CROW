using System.Numerics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Crow.Record;

/// <summary>Réduit une image NV12 sur la carte graphique. Chaque pixel écrit est la moyenne de ceux qu'il remplace : le texte reste lisible.</summary>
sealed class Scaler : IDisposable
{
    const string Shader = """
        Texture2D image : register(t0);
        SamplerState smooth : register(s0);
        cbuffer Look : register(b0) { float2 cell; float shift; float count; }; // un pixel écrit, en part de l'image
        void VS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD)
        {
            uv = float2(id & 1, id >> 1);
            pos = float4(uv.x * 2 - 1, 1 - uv.y * 2, 0, 1);
        }
        float4 PS(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
        {
            float4 sum = 0;
            [loop] for (float y = 0; y < count; y++)
                [loop] for (float x = 0; x < count; x++)
                    sum += image.SampleLevel(smooth, uv + float2(shift, 0) + ((float2(x, y) + 0.5) / count - 0.5) * cell, 0);
            return sum / (count * count);
        }
        """;

    readonly ID3D11DeviceContext context;
    readonly ID3D11Multithread threads;
    readonly ID3D11VertexShader vertices;
    readonly ID3D11PixelShader pixels;
    readonly ID3D11SamplerState smooth;
    readonly ID3D11Buffer look;
    readonly ID3D11ShaderResourceView luma, chroma;
    readonly int width, height;
    readonly Vector4 fine, coarse;

    /// <param name="from">Image à réduire, remplie avant chaque <see cref="Draw"/>.</param>
    public Scaler(ID3D11Device device, ID3D11Texture2D from, int width, int height)
    {
        (this.width, this.height, context) = (width, height, device.ImmediateContext);
        threads = device.QueryInterface<ID3D11Multithread>();
        using (var code = Compositor.Compile(Shader, "VS", "vs_4_0")) vertices = device.CreateVertexShader(code);
        using (var code = Compositor.Compile(Shader, "PS", "ps_4_0")) pixels = device.CreatePixelShader(code);
        smooth = device.CreateSamplerState(new(Filter.MinMagMipLinear, TextureAddressMode.Clamp));
        look = device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
        ID3D11ShaderResourceView Plane(Format format) => device.CreateShaderResourceView(from, new ShaderResourceViewDescription(ShaderResourceViewDimension.Texture2D, format, 0, 1));
        (luma, chroma) = (Plane(Format.R8_UNorm), Plane(Format.R8G8_UNorm));
        float scale = (float)from.Description.Width / width, count = MathF.Ceiling(Math.Max(scale, (float)from.Description.Height / height));
        fine = new(1f / width, 1f / height, 0, count);
        coarse = new(2f / width, 2f / height, 0.5f * (1 - scale) / from.Description.Width, count); // la couleur est calée sur la colonne de gauche
    }

    public void Draw(VideoFrame to)
    {
        threads.Enter(); // l'encodeur se sert du même contexte, depuis un autre fil
        try
        {
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            context.VSSetShader(vertices);
            context.PSSetShader(pixels);
            context.PSSetSampler(0, smooth);
            context.PSSetConstantBuffer(0, look);
            foreach (var (image, target, about, part) in new[] { (luma, to.Luma, fine, 1), (chroma, to.Chroma, coarse, 2) })
            {
                context.UpdateSubresource(about, look);
                context.OMSetRenderTargets(target);
                context.RSSetViewport(0, 0, width / part, height / part);
                context.PSSetShaderResource(0, image);
                context.Draw(4, 0);
            }
            context.ClearState(); // aucune image ne reste attachée
        }
        finally { threads.Leave(); }
    }

    public void Dispose() { chroma.Dispose(); luma.Dispose(); look.Dispose(); smooth.Dispose(); pixels.Dispose(); vertices.Dispose(); threads.Dispose(); }
}
