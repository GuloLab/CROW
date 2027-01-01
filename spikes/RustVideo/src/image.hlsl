// VS, PS, Y et UV viennent tels quels de src/Crow/Record/Compositor.cs. Faux et Bande n'existent que pour l'essai.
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

cbuffer Essai : register(b1) { uint numero; uint flash; uint defile; uint reste; };
// Numéro d'image en 20 carrés de 32 pixels, bit de poids faible à gauche.
float4 Bande(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    return (numero >> ((uint)pos.x / 32)) & 1;
}
// Faux écran : texte et bruit qui défilent, comme P-05, avec numéro, mire de couleurs et carré du flash.
float4 Faux(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    static const float3 mire[6] = { float3(1, 0, 0), float3(0, 1, 0), float3(0, 0, 1), float3(1, 1, 1), float3(0, 0, 0), float3(0.5, 0.5, 0.5) };
    uint2 p = (uint2)pos.xy;
    if (p.y < 32 && p.x < 640) return Bande(pos, uv);
    if (p.y < 96 && p.x < 384) return float4(mire[p.x / 64], 1);
    if (p.y < 352 && p.x < 256) return flash;
    if (p.x / 320 % 4 == 0 && p.y / 240 % 3 == 0) // bruit neuf à chaque image : rien à prédire, l'encodeur atteint son débit
    {
        uint g = (p.y * 2560 + p.x) * 747796405 + numero * 2891336453;
        g = ((g >> ((g >> 28) + 4)) ^ g) * 277803737;
        return float4((g >> uint3(0, 8, 16) & 255) / 255.0, 1);
    }
    return image.Load(int3(p.x, (p.y + defile) % 2880, 0));
}
