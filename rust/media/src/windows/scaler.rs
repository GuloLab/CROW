//! Réduit une image NV12 sur la carte graphique, en NV12 pour l'encodeur ou en couleurs pour l'écran et le GIF.
//! Chaque pixel écrit est la moyenne de ceux qu'il remplace : le texte reste lisible.
use super::shared::*;
use std::io;
use windows::{Win32::Graphics::{Direct3D::{Fxc::D3DCompile, *}, Direct3D11::*, Dxgi::Common::*}, core::{PCSTR, s}};

const SHADER: &str = "
Texture2D image : register(t0);
Texture2D colors : register(t1);
SamplerState smooth : register(s0);
cbuffer Look : register(b0) { float2 cell; float shift; float count; }; // un pixel écrit, en part de l'image
void VS(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD)
{
    uv = float2(id & 1, id >> 1);
    pos = float4(uv.x * 2 - 1, 1 - uv.y * 2, 0, 1);
}
float4 mean(Texture2D from, float2 uv)
{
    float4 sum = 0;
    [loop] for (float y = 0; y < count; y++)
        [loop] for (float x = 0; x < count; x++)
            sum += from.SampleLevel(smooth, uv + ((float2(x, y) + 0.5) / count - 0.5) * cell, 0);
    return sum / (count * count);
}
float4 Same(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target { return mean(image, uv + float2(shift, 0)); }
// Depuis le BT.709 de 16 à 235 qu'écrit CROW.
float4 Seen(float4 pos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float y = (mean(image, uv).r * 255 - 16) * 1.164383;
    float2 c = mean(colors, uv + float2(shift, 0)).rg * 255 - 128;
    return float4(float3(y + 1.792741 * c.y, y - 0.213249 * c.x - 0.532909 * c.y, y + 2.112402 * c.x) / 255, 1);
}
";

fn compile(name: PCSTR, model: PCSTR) -> io::Result<Vec<u8>> {
    let mut code = None;
    unsafe {
        D3DCompile(SHADER.as_ptr().cast(), SHADER.len(), PCSTR::null(), None, None, name, model, 0, 0, &mut code, None)?;
        let code = code.ok_or_else(missing)?;
        Ok(std::slice::from_raw_parts(code.GetBufferPointer().cast::<u8>(), code.GetBufferSize()).to_vec())
    }
}

pub struct Scaler { vertices: ID3D11VertexShader, same: ID3D11PixelShader, seen: ID3D11PixelShader, smooth: ID3D11SamplerState, look: ID3D11Buffer, luma: ID3D11ShaderResourceView, chroma: ID3D11ShaderResourceView, from: (f32, f32) }

impl Scaler {
    /// `from` : image à réduire, remplie avant chaque dessin.
    pub fn new(gpu: &Gpu, from: &ID3D11Texture2D) -> io::Result<Scaler> {
        let plane = |format| -> io::Result<ID3D11ShaderResourceView> {
            let about = D3D11_SHADER_RESOURCE_VIEW_DESC { Format: format, ViewDimension: D3D_SRV_DIMENSION_TEXTURE2D, Anonymous: D3D11_SHADER_RESOURCE_VIEW_DESC_0 { Texture2D: D3D11_TEX2D_SRV { MostDetailedMip: 0, MipLevels: 1 } } };
            let mut view = None;
            unsafe { gpu.d3d.CreateShaderResourceView(from, Some(&about), Some(&mut view))?; }
            view.ok_or_else(missing)
        };
        let pixels = |name| -> io::Result<ID3D11PixelShader> {
            let mut shader = None;
            unsafe { gpu.d3d.CreatePixelShader(&compile(name, s!("ps_4_0"))?, None, Some(&mut shader))?; }
            shader.ok_or_else(missing)
        };
        let (mut vertices, mut smooth, mut look, mut size) = (None, None, None, D3D11_TEXTURE2D_DESC::default());
        unsafe {
            gpu.d3d.CreateVertexShader(&compile(s!("VS"), s!("vs_4_0"))?, None, Some(&mut vertices))?;
            let edge = D3D11_TEXTURE_ADDRESS_CLAMP;
            gpu.d3d.CreateSamplerState(&D3D11_SAMPLER_DESC { Filter: D3D11_FILTER_MIN_MAG_MIP_LINEAR, AddressU: edge, AddressV: edge, AddressW: edge, MaxLOD: f32::MAX, ..Default::default() }, Some(&mut smooth))?;
            gpu.d3d.CreateBuffer(&D3D11_BUFFER_DESC { ByteWidth: 16, BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32, ..Default::default() }, None, Some(&mut look))?;
            from.GetDesc(&mut size);
        }
        Ok(Scaler {
            vertices: vertices.ok_or_else(missing)?, same: pixels(s!("Same"))?, seen: pixels(s!("Seen"))?, smooth: smooth.ok_or_else(missing)?, look: look.ok_or_else(missing)?,
            luma: plane(DXGI_FORMAT_R8_UNORM)?, chroma: plane(DXGI_FORMAT_R8G8_UNORM)?, from: (size.Width as f32, size.Height as f32),
        })
    }

    /// Vers une image NV12, par ses deux plans.
    pub fn same(&self, gpu: &Gpu, luma: &ID3D11RenderTargetView, chroma: &ID3D11RenderTargetView, width: i32, height: i32) {
        let (w, h) = (width as f32, height as f32);
        let (scale, count) = (self.from.0 / w, self.count(w, h));
        gpu.alone(|c| {
            self.pass(c, &self.same, [&self.luma, &self.luma], luma, [1.0 / w, 1.0 / h, 0.0, count], w, h);
            self.pass(c, &self.same, [&self.chroma, &self.chroma], chroma, [2.0 / w, 2.0 / h, 0.5 * (1.0 - scale) / self.from.0, count], w / 2.0, h / 2.0); // la couleur est calée sur la colonne de gauche
            unsafe { c.ClearState(); } // aucune image ne reste attachée
        });
    }

    /// Vers une image en couleurs.
    pub fn seen(&self, gpu: &Gpu, to: &ID3D11RenderTargetView, width: i32, height: i32) {
        let (w, h) = (width as f32, height as f32);
        gpu.alone(|c| { self.pass(c, &self.seen, [&self.luma, &self.chroma], to, [1.0 / w, 1.0 / h, 0.5 / self.from.0, self.count(w, h)], w, h); unsafe { c.ClearState(); } });
    }

    fn count(&self, w: f32, h: f32) -> f32 { (self.from.0 / w).max(self.from.1 / h).ceil() }

    fn pass(&self, c: &ID3D11DeviceContext, shader: &ID3D11PixelShader, images: [&ID3D11ShaderResourceView; 2], to: &ID3D11RenderTargetView, look: [f32; 4], w: f32, h: f32) {
        unsafe {
            c.UpdateSubresource(&self.look, 0, None, look.as_ptr().cast(), 0, 0);
            c.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
            c.VSSetShader(&self.vertices, None);
            c.PSSetShader(shader, None);
            c.PSSetSamplers(0, Some(&[Some(self.smooth.clone())]));
            c.PSSetConstantBuffers(0, Some(&[Some(self.look.clone())]));
            c.OMSetRenderTargets(Some(&[Some(to.clone())]), None);
            c.RSSetViewports(Some(&[D3D11_VIEWPORT { Width: w, Height: h, MaxDepth: 1.0, ..Default::default() }]));
            c.PSSetShaderResources(0, Some(&images.map(|i| Some(i.clone()))));
            c.Draw(4, 0);
        }
    }
}

/// Image en couleurs de la taille voulue, relue par le processeur.
pub struct Canvas { target: ID3D11RenderTargetView, drawn: ID3D11Texture2D, read: ID3D11Texture2D, pub width: i32, pub height: i32 }

impl Canvas {
    /// `format` : ordre des couleurs, sur 8 bits.
    pub fn new(gpu: &Gpu, width: i32, height: i32, format: DXGI_FORMAT) -> io::Result<Canvas> {
        let drawn = gpu.texture(width, height, format, Use::Drawn)?;
        Ok(Canvas { target: gpu.target(&drawn, format)?, drawn, read: gpu.texture(width, height, format, Use::Read)?, width, height })
    }
    /// `each` reçoit chaque ligne.
    pub fn draw(&self, gpu: &Gpu, scaler: &Scaler, mut each: impl FnMut(usize, &[u8])) -> io::Result<()> {
        scaler.seen(gpu, &self.target, self.width, self.height);
        unsafe { gpu.context.CopyResource(&self.read, &self.drawn); }
        let wide = self.width as usize * 4;
        gpu.lines(&self.read, self.height, false, |lines, pitch| for y in 0..self.height as usize { each(y, &lines[y * pitch..][..wide]); })
    }
}
