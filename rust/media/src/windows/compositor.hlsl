Texture2D image : register(t0);
SamplerState smooth : register(s0);
cbuffer Look : register(b0) { float white; float3 shape; };
void VS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD)
{
    uv = float2(id & 1, id >> 1);
    pos = float4(uv.x * 2 - 1, 1 - uv.y * 2, 0, 1);
}
// Mêmes règles que HdrToSdr, qui traite les images fixes : le blanc SDR devient 1, et au-delà la teinte est gardée.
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
