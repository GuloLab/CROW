cbuffer Essai : register(b0) { uint number; uint flash; uint moved; uint rest; };
// Numéro d'image en 20 carrés de 32 pixels, bit de poids faible à gauche.
float4 Band(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target { return (number >> ((uint)pos.x / 32)) & 1; }
// Faux écran : du bruit et des lignes de texte qui défilent, un numéro, six couleurs témoins, et un carré qui s'allume.
float4 Fake(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    static const float3 colors[6] = { float3(1, 0, 0), float3(0, 1, 0), float3(0, 0, 1), float3(1, 1, 1), float3(0, 0, 0), float3(0.5, 0.5, 0.5) };
    uint2 p = (uint2)pos.xy;
    if (p.y < 32 && p.x < 640) return Band(pos, uv);
    if (p.y < 96 && p.x < 384) return float4(colors[p.x / 64], 1);
    if (p.y < 352 && p.x < 256) return flash;
    if (p.x / 320 % 4 == 0 && p.y / 240 % 3 == 0) // bruit neuf à chaque image : rien à prédire, l'encodeur atteint son débit
    {
        uint g = (p.y * 2560 + p.x) * 747796405 + number * 2891336453;
        g = ((g >> ((g >> 28) + 4)) ^ g) * 277803737;
        return float4((g >> uint3(0, 8, 16) & 255) / 255.0, 1);
    }
    uint y = p.y + moved, rank = y / 22;
    return y % 22 < 14 && ((p.x * 7919) ^ (rank * 104729)) % 13 < 5 ? 0.12 : 0.92;
}
