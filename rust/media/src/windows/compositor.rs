//! Dessine sur la carte graphique les écrans ou la fenêtre filmés dans l'image de la vidéo, couleurs HDR comprises.
use super::{device::{Device, made}, file::Frame};
use crate::recording::Place;
use windows::{Win32::Graphics::{Direct3D::{Fxc::D3DCompile, *}, Direct3D11::*, Dxgi::Common::*}, core::*};

pub(crate) const SHADERS: &str = include_str!("compositor.hlsl");

fn compile(shaders: &str, entry: PCSTR, model: PCSTR) -> Result<Vec<u8>> {
    let code: ID3DBlob = made(|code| unsafe { D3DCompile(shaders.as_ptr().cast(), shaders.len(), PCSTR::null(), None, None, entry, model, 0, 0, code, None) })?;
    Ok(unsafe { std::slice::from_raw_parts(code.GetBufferPointer() as *const u8, code.GetBufferSize()) }.to_vec())
}

/// Ce qu'il faut pour poser une image dans un rectangle d'une autre.
pub(crate) struct Brush { vertices: ID3D11VertexShader, smooth: ID3D11SamplerState, look: ID3D11Buffer }

impl Brush {
    pub fn new(device: &Device) -> Result<Brush> {
        let edge = D3D11_TEXTURE_ADDRESS_CLAMP;
        let sampler = D3D11_SAMPLER_DESC { Filter: D3D11_FILTER_MIN_MAG_MIP_LINEAR, AddressU: edge, AddressV: edge, AddressW: edge, MaxLOD: f32::MAX, ..Default::default() };
        let buffer = D3D11_BUFFER_DESC { ByteWidth: 16, BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32, ..Default::default() };
        let code = compile(SHADERS, s!("VS"), s!("vs_4_0"))?;
        Ok(Brush {
            vertices: made(|v| unsafe { device.d3d.CreateVertexShader(&code, None, Some(v)) })?,
            smooth: made(|s| unsafe { device.d3d.CreateSamplerState(&sampler, Some(s)) })?,
            look: made(|b| unsafe { device.d3d.CreateBuffer(&buffer, None, Some(b)) })?,
        })
    }

    pub fn shader(device: &Device, shaders: &str, entry: PCSTR) -> Result<ID3D11PixelShader> {
        let code = compile(shaders, entry, s!("ps_4_0"))?;
        made(|s| unsafe { device.d3d.CreatePixelShader(&code, None, Some(s)) })
    }

    pub fn start(&self, c: &ID3D11DeviceContext) {
        unsafe {
            c.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
            c.VSSetShader(&self.vertices, None);
            c.PSSetSamplers(0, Some(&[Some(self.smooth.clone())]));
            c.PSSetConstantBuffers(0, Some(&[Some(self.look.clone())]));
        }
    }

    pub fn set(&self, c: &ID3D11DeviceContext, look: [f32; 4]) { unsafe { c.UpdateSubresource(&self.look, 0, None, look.as_ptr().cast(), 0, 0) } }
}

pub(crate) fn pass(c: &ID3D11DeviceContext, shader: &ID3D11PixelShader, image: Option<&ID3D11ShaderResourceView>, target: &ID3D11RenderTargetView, place: Place) {
    unsafe {
        c.PSSetShaderResources(0, Some(&[None])); // ce qui vient d'être dessiné devient lisible
        c.OMSetRenderTargets(Some(&[Some(target.clone())]), None);
        c.RSSetViewports(Some(&[D3D11_VIEWPORT { TopLeftX: place.x, TopLeftY: place.y, Width: place.width, Height: place.height, MinDepth: 0.0, MaxDepth: 1.0 }]));
        c.PSSetShader(shader, None);
        c.PSSetShaderResources(0, Some(&[image.cloned()]));
        c.Draw(4, 0);
    }
}

pub struct Compositor {
    device: Device,
    brush: Brush,
    pixels: ID3D11PixelShader,
    over: ID3D11PixelShader,
    round: ID3D11PixelShader,
    luma: ID3D11PixelShader,
    chroma: ID3D11PixelShader,
    blend: ID3D11BlendState,
    /// Dernière image dessinée, en RVB.
    pub canvas: ID3D11Texture2D,
    target: ID3D11RenderTargetView,
    image: ID3D11ShaderResourceView,
    width: f32,
    height: f32,
}

/// Image, place dans la vidéo, et blanc SDR pour une image HDR (sinon 0) ; pour une marque, son opacité.
pub type Layer<'a> = (&'a ID3D11ShaderResourceView, Place, f32);

impl Compositor {
    pub fn new(device: &Device, width: i32, height: i32) -> Result<Compositor> {
        let shader = |entry| Brush::shader(device, SHADERS, entry);
        let mut blend = D3D11_BLEND_DESC::default();
        blend.RenderTarget[0] = D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable: true.into(), SrcBlend: D3D11_BLEND_ONE, DestBlend: D3D11_BLEND_INV_SRC_ALPHA, BlendOp: D3D11_BLEND_OP_ADD,
            SrcBlendAlpha: D3D11_BLEND_ONE, DestBlendAlpha: D3D11_BLEND_INV_SRC_ALPHA, BlendOpAlpha: D3D11_BLEND_OP_ADD, RenderTargetWriteMask: D3D11_COLOR_WRITE_ENABLE_ALL.0 as u8,
        };
        let canvas = device.texture(width as u32, height as u32, DXGI_FORMAT_B8G8R8A8_UNORM, None)?;
        Ok(Compositor {
            brush: Brush::new(device)?, pixels: shader(s!("PS"))?, over: shader(s!("Over"))?, round: shader(s!("Face"))?, luma: shader(s!("Y"))?, chroma: shader(s!("UV"))?,
            blend: made(|b| unsafe { device.d3d.CreateBlendState(&blend, Some(b)) })?,
            target: device.target(&canvas, DXGI_FORMAT_B8G8R8A8_UNORM)?, image: device.view(&canvas)?, canvas,
            device: device.clone(), width: width as f32, height: height as f32,
        })
    }

    /// `frame` reçoit l'image, dans les couleurs de la vidéo. Ce qui dépasse des vues est coupé, le reste est noir.
    /// `face` : webcam et sa forme, sous les marques.
    pub fn draw(&self, frame: Option<&Frame>, views: &[Layer], face: Option<(&ID3D11ShaderResourceView, Place, [f32; 4])>, marks: &[Layer]) {
        self.device.alone(|c| unsafe {
            self.brush.start(c);
            c.ClearRenderTargetView(&self.target, &[0.0, 0.0, 0.0, 1.0]);
            for (image, place, white) in views {
                self.brush.set(c, [*white, 0.0, 0.0, 0.0]);
                pass(c, &self.pixels, Some(image), &self.target, *place);
            }
            c.OMSetBlendState(&self.blend, None, u32::MAX);
            if let Some((image, place, shape)) = face {
                self.brush.set(c, shape);
                pass(c, &self.round, Some(image), &self.target, place);
            }
            for (image, place, opacity) in marks {
                self.brush.set(c, [*opacity, 0.0, 0.0, 0.0]);
                pass(c, &self.over, Some(image), &self.target, *place);
            }
            c.OMSetBlendState(None, None, u32::MAX);
            if let Some(frame) = frame {
                let whole = Place { x: 0.0, y: 0.0, width: self.width, height: self.height };
                pass(c, &self.luma, Some(&self.image), &frame.luma, whole);
                pass(c, &self.chroma, Some(&self.image), &frame.chroma, Place { width: self.width / 2.0, height: self.height / 2.0, ..whole });
            }
        });
    }
}
