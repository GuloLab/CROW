//! Carte graphique : faux écran, dessin et conversion en NV12 (repris de Compositor.cs).
use crate::fichier::Image;
use std::sync::Mutex;
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::{Direct3D::{Fxc::D3DCompile, *}, Direct3D11::*, Dxgi::{Common::*, *}};
use windows::core::*;

pub const HAUT_DEFILE: u32 = 2880;

/// Carte n° `numero` de Windows, et son nom.
pub fn carte(numero: u32) -> Result<(ID3D11Device, String)> {
    unsafe {
        let adaptateur: IDXGIAdapter = CreateDXGIFactory1::<IDXGIFactory1>()?.EnumAdapters(numero)?;
        let nom = String::from_utf16_lossy(&adaptateur.GetDesc()?.Description).trim_end_matches('\0').to_string();
        let mut device = None;
        D3D11CreateDevice(&adaptateur, D3D_DRIVER_TYPE_UNKNOWN, HMODULE::default(), D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT, None, D3D11_SDK_VERSION, Some(&mut device), None, None)?;
        let device: ID3D11Device = device.unwrap();
        let _ = device.cast::<ID3D11Multithread>()?.SetMultithreadProtected(true); // l'encodeur se sert du même contexte, depuis un autre fil
        Ok((device, nom))
    }
}

pub fn texture(device: &ID3D11Device, l: u32, h: u32, format: DXGI_FORMAT, contenu: Option<&[u32]>) -> Result<ID3D11Texture2D> {
    let d = D3D11_TEXTURE2D_DESC { Width: l, Height: h, MipLevels: 1, ArraySize: 1, Format: format, SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
        BindFlags: (D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0) as u32, ..Default::default() };
    let donnees = contenu.map(|c| D3D11_SUBRESOURCE_DATA { pSysMem: c.as_ptr().cast(), SysMemPitch: l * 4, SysMemSlicePitch: 0 });
    let mut t = None;
    unsafe { device.CreateTexture2D(&d, donnees.as_ref().map(|p| p as *const _), Some(&mut t))? };
    Ok(t.unwrap())
}

pub fn vue(device: &ID3D11Device, t: &ID3D11Texture2D) -> Result<ID3D11ShaderResourceView> {
    let mut v = None;
    unsafe { device.CreateShaderResourceView(t, None, Some(&mut v))? };
    Ok(v.unwrap())
}

/// `format` choisit le plan d'une texture NV12 : R8 pour la luminance, R8G8 pour la couleur.
pub fn cible(device: &ID3D11Device, t: &ID3D11Texture2D, format: DXGI_FORMAT) -> Result<ID3D11RenderTargetView> {
    let d = D3D11_RENDER_TARGET_VIEW_DESC { Format: format, ViewDimension: D3D11_RTV_DIMENSION_TEXTURE2D, Anonymous: D3D11_RENDER_TARGET_VIEW_DESC_0 { Texture2D: D3D11_TEX2D_RTV { MipSlice: 0 } } };
    let mut v = None;
    unsafe { device.CreateRenderTargetView(t, Some(&d), Some(&mut v))? };
    Ok(v.unwrap())
}

const SHADERS: &str = include_str!("image.hlsl");
fn compile(entree: PCSTR, modele: PCSTR) -> Result<Vec<u8>> {
    let (mut code, mut erreurs) = (None, None);
    unsafe {
        let r = D3DCompile(SHADERS.as_ptr().cast(), SHADERS.len(), PCSTR::null(), None, None, entree, modele, 0, 0, &mut code, Some(&mut erreurs));
        let texte = |b: &ID3DBlob| std::slice::from_raw_parts(b.GetBufferPointer() as *const u8, b.GetBufferSize()).to_vec();
        if let Err(e) = r { panic!("shader : {e} {}", erreurs.as_ref().map(|b| String::from_utf8_lossy(&texte(b)).to_string()).unwrap_or_default()) }
        Ok(texte(code.as_ref().unwrap()))
    }
}

pub struct Dessin {
    contexte: ID3D11DeviceContext,
    fils: ID3D11Multithread,
    sommets: ID3D11VertexShader,
    pixels: ID3D11PixelShader, luma: ID3D11PixelShader, chroma: ID3D11PixelShader, faux: ID3D11PixelShader, bande: ID3D11PixelShader,
    lissage: ID3D11SamplerState,
    look: ID3D11Buffer, essai: ID3D11Buffer,
    toile: ID3D11RenderTargetView, toile_lue: ID3D11ShaderResourceView,
    ecran: ID3D11Texture2D, ecran_cible: ID3D11RenderTargetView, ecran_lu: ID3D11ShaderResourceView,
    defile: ID3D11ShaderResourceView,
    porte: Mutex<()>, // entre l'arrivée d'une image et son dessin, comme dans Recorder.cs
    pub l: u32, pub h: u32,
}

impl Dessin {
    pub fn new(device: &ID3D11Device, l: u32, h: u32) -> Result<Self> {
        let tampon = || { let mut b = None; unsafe { device.CreateBuffer(&D3D11_BUFFER_DESC { ByteWidth: 16, BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32, ..Default::default() }, None, Some(&mut b)).map(|_| b.unwrap()) } };
        let nuance = |nom| { let mut s = None; let code = compile(nom, s!("ps_4_0"))?; unsafe { device.CreatePixelShader(&code, None, Some(&mut s)).map(|_| s.unwrap()) } };
        let (mut sommets, mut lissage) = (None, None);
        let bgra = DXGI_FORMAT_B8G8R8A8_UNORM;
        let (toile, ecran) = (texture(device, l, h, bgra, None)?, texture(device, l, h, bgra, None)?);
        unsafe {
            device.CreateVertexShader(&compile(s!("VS"), s!("vs_4_0"))?, None, Some(&mut sommets))?;
            let bord = D3D11_TEXTURE_ADDRESS_CLAMP;
            device.CreateSamplerState(&D3D11_SAMPLER_DESC { Filter: D3D11_FILTER_MIN_MAG_MIP_LINEAR, AddressU: bord, AddressV: bord, AddressW: bord, MaxLOD: f32::MAX, ..Default::default() }, Some(&mut lissage))?;
            Ok(Self {
                contexte: device.GetImmediateContext()?, fils: device.cast()?, sommets: sommets.unwrap(), lissage: lissage.unwrap(),
                pixels: nuance(s!("PS"))?, luma: nuance(s!("Y"))?, chroma: nuance(s!("UV"))?, faux: nuance(s!("Faux"))?, bande: nuance(s!("Bande"))?,
                look: tampon()?, essai: tampon()?,
                toile: cible(device, &toile, bgra)?, toile_lue: vue(device, &toile)?,
                ecran_cible: cible(device, &ecran, bgra)?, ecran_lu: vue(device, &ecran)?, ecran,
                defile: vue(device, &texture(device, l, HAUT_DEFILE, bgra, Some(&papier(l)))?)?, porte: Mutex::new(()), l, h,
            })
        }
    }

    fn passe(&self, shader: &ID3D11PixelShader, image: Option<&ID3D11ShaderResourceView>, vers: &ID3D11RenderTargetView, l: u32, h: u32) {
        let c = &self.contexte;
        unsafe {
            c.PSSetShaderResources(0, Some(&[None])); // ce qui vient d'être dessiné devient lisible
            c.OMSetRenderTargets(Some(&[Some(vers.clone())]), None);
            c.RSSetViewports(Some(&[D3D11_VIEWPORT { Width: l as f32, Height: h as f32, MaxDepth: 1.0, ..Default::default() }]));
            c.PSSetShader(shader, None);
            c.PSSetShaderResources(0, Some(&[image.cloned()]));
            c.Draw(4, 0);
        }
    }

    fn dessine(&self, f: impl FnOnce(&ID3D11DeviceContext)) {
        let _porte = self.porte.lock().unwrap();
        unsafe {
            self.fils.Enter();
            let c = &self.contexte;
            c.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
            c.VSSetShader(&self.sommets, None);
            c.PSSetSamplers(0, Some(&[Some(self.lissage.clone())]));
            c.PSSetConstantBuffers(0, Some(&[Some(self.look.clone()), Some(self.essai.clone())]));
            f(c);
            c.ClearState();
            self.fils.Leave();
        }
    }

    fn regle(&self, tampon: &ID3D11Buffer, v: &[u32; 4]) { unsafe { self.contexte.UpdateSubresource(tampon, 0, None, v.as_ptr().cast(), 0, 0) } }

    /// Renouvelle le faux écran, depuis le fil de la source, comme le ferait Windows.Graphics.Capture.
    pub fn faux_ecran(&self, numero: u32, flash: bool) {
        self.dessine(|_| {
            self.regle(&self.essai, &[numero, flash as u32, numero.wrapping_mul(4) % HAUT_DEFILE, 0]);
            self.passe(&self.faux, Some(&self.defile), &self.ecran_cible, self.l, self.h);
        });
    }

    /// Garde l'image livrée par Windows.Graphics.Capture.
    pub fn garde(&self, de: &ID3D11Texture2D) {
        let coupe = D3D11_BOX { left: 0, top: 0, front: 0, right: self.l, bottom: self.h, back: 1 };
        self.dessine(|c| unsafe { c.CopySubresourceRegion(&self.ecran, 0, 0, 0, 0, de, 0, Some(&coupe)) });
    }

    /// Compose la dernière image reçue et la convertit en NV12. `numero` : bande à poser dessus, pour le vrai écran qui n'en a pas.
    pub fn image(&self, vers: &Image, numero: Option<u32>) {
        self.dessine(|_| {
            self.regle(&self.look, &[0; 4]); // blanc SDR à 0 : image déjà en 8 bits
            self.passe(&self.pixels, Some(&self.ecran_lu), &self.toile, self.l, self.h);
            if let Some(n) = numero {
                self.regle(&self.essai, &[n, 0, 0, 0]);
                self.passe(&self.bande, None, &self.toile, 640, 32);
            }
            self.passe(&self.luma, Some(&self.toile_lue), &vers.luma, self.l, self.h);
            self.passe(&self.chroma, Some(&self.toile_lue), &vers.chroma, self.l / 2, self.h / 2);
        });
    }
}

/// Texte de P-05, qui défile. Le bruit est ajouté par le shader.
fn papier(l: u32) -> Vec<u32> {
    (0..HAUT_DEFILE).flat_map(|y| (0..l).map(move |x| (x, y))).map(|(x, y)| {
        let v = if y % 22 < 14 && (x.wrapping_mul(7919) ^ (y / 22).wrapping_mul(104729)) % 13 < 5 { 30 } else { 235 };
        0xFF000000 | (v - x * 20 / l) << 16 | v << 8 | v
    }).collect()
}
