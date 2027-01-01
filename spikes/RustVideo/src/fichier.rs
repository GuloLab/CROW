//! Écriture du MP4 fragmenté par Media Foundation (repris de VideoFile.cs).
use crate::{dessin, son::CADENCE};
use windows::Win32::Graphics::{Direct3D11::*, Dxgi::Common::*};
use windows::Win32::Media::MediaFoundation::*;
use windows::core::*;

const IMAGES: usize = 13; // douze pour l'encodeur, et celle qui attend la suivante

pub struct Image { texture: ID3D11Texture2D, pub luma: ID3D11RenderTargetView, pub chroma: ID3D11RenderTargetView, repos: u32 }

pub struct Fichier {
    writer: IMFSinkWriter,
    images: Vec<Image>,
    attente: Option<IMFSample>,
    pub encodeur: String, pub materiel: bool,
    octets: u32, fps: i64,
}

pub fn attributs() -> Result<IMFAttributes> { let mut a = None; unsafe { MFCreateAttributes(&mut a, 8)? }; Ok(a.unwrap()) }

/// Seul moyen de savoir si l'encodeur a rendu la texture : compter ses références, comme CROW.
fn references(t: &ID3D11Texture2D) -> u32 {
    unsafe {
        let brut = t.as_raw();
        let table = *(brut as *mut *const IUnknown_Vtbl);
        ((*table).AddRef)(brut);
        ((*table).Release)(brut)
    }
}

pub fn type_son(format: &GUID, octets: u32) -> Result<IMFMediaType> {
    unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
        t.SetGUID(&MF_MT_SUBTYPE, format)?;
        for (cle, v) in [(MF_MT_AUDIO_BITS_PER_SAMPLE, 16), (MF_MT_AUDIO_SAMPLES_PER_SECOND, CADENCE as u32), (MF_MT_AUDIO_NUM_CHANNELS, 2), (MF_MT_AUDIO_AVG_BYTES_PER_SECOND, octets)] { t.SetUINT32(&cle, v)?; }
        Ok(t)
    }
}

fn type_image(format: &GUID, l: u32, h: u32, fps: u32) -> Result<IMFMediaType> {
    unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
        t.SetGUID(&MF_MT_SUBTYPE, format)?;
        for (cle, a, b) in [(MF_MT_FRAME_SIZE, l, h), (MF_MT_FRAME_RATE, fps, 1), (MF_MT_PIXEL_ASPECT_RATIO, 1, 1)] { t.SetUINT64(&cle, (a as u64) << 32 | b as u64)?; }
        for (cle, v) in [(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0), (MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235.0), (MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709.0), (MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709.0), (MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709.0)] { t.SetUINT32(&cle, v as u32)?; }
        Ok(t)
    }
}

impl Fichier {
    /// Carte graphique d'abord si elle est demandée ; en cas d'échec, encodeur de Windows.
    /// `panne` : échec simulé une fois l'encodeur ouvert et le fichier créé, le cas le plus gênant pour le repli.
    pub fn ouvre(chemin: &str, device: &ID3D11Device, l: u32, h: u32, fps: u32, debit: u32, materiel: bool, panne: bool) -> Result<Self> {
        if materiel {
            match Self::new(chemin, device, l, h, fps, debit, true).and_then(|f| if panne { Err(Error::new(MF_E_HW_MFT_FAILED_START_STREAMING, "panne simulée")) } else { Ok(f) }) {
                Ok(f) => return Ok(f),
                Err(e) => println!("REPLI LOGICIEL, l'encodeur de la carte graphique a refusé : {e}"),
            }
        }
        Self::new(chemin, device, l, h, fps, debit, false)
    }

    fn new(chemin: &str, device: &ID3D11Device, l: u32, h: u32, fps: u32, debit: u32, materiel: bool) -> Result<Self> {
        unsafe {
            let (mut jeton, mut manager) = (0, None);
            MFCreateDXGIDeviceManager(&mut jeton, &mut manager)?;
            let manager = manager.unwrap();
            manager.ResetDevice(device, jeton)?;
            let a = attributs()?;
            a.SetUINT32(&MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, materiel as u32)?;
            a.SetUINT32(&MF_SINK_WRITER_DISABLE_THROTTLING, 1)?;
            a.SetUnknown(&MF_SINK_WRITER_D3D_MANAGER, &manager)?;
            a.SetGUID(&MF_TRANSCODE_CONTAINERTYPE, &MFTranscodeContainerType_FMPEG4)?;
            let writer = MFCreateSinkWriterFromURL(&HSTRING::from(chemin), None, &a)?;

            let sortie = type_image(&MFVideoFormat_H264, l, h, fps)?;
            sortie.SetUINT32(&MF_MT_AVG_BITRATE, debit)?;
            sortie.SetUINT32(&MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_High.0 as u32)?;
            sortie.SetUINT32(&MF_MT_MAX_KEYFRAME_SPACING, 2 * fps)?;
            let video = writer.AddStream(&sortie)?;
            let options = attributs()?;
            options.SetUINT32(&CODECAPI_AVEncMPVDefaultBPictureCount, 0)?; // les images B retardent la vidéo de deux images (P-05)
            writer.SetInputMediaType(video, &type_image(&MFVideoFormat_NV12, l, h, fps)?, &options)?;

            let son = writer.AddStream(&type_son(&MFAudioFormat_AAC, 24_000)?)?;
            let pcm = type_son(&MFAudioFormat_PCM, CADENCE as u32 * 4)?;
            pcm.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, 4)?;
            writer.SetInputMediaType(son, &pcm, None)?;
            assert!((video, son) == (0, 1));
            writer.BeginWriting()?;
            let (encodeur, materiel) = encodeur(&writer)?;

            let images = (0..IMAGES).map(|_| {
                let texture = dessin::texture(device, l, h, DXGI_FORMAT_NV12, None)?;
                let (luma, chroma) = (dessin::cible(device, &texture, DXGI_FORMAT_R8_UNORM)?, dessin::cible(device, &texture, DXGI_FORMAT_R8G8_UNORM)?);
                Ok(Image { repos: references(&texture), texture, luma, chroma })
            }).collect::<Result<_>>()?;
            Ok(Self { writer, images, attente: None, encodeur, materiel, octets: l * h * 3 / 2, fps: fps as i64 })
        }
    }

    /// Rang d'une image libre ; rien si toutes attendent l'encodeur.
    pub fn libre(&self) -> Option<usize> { self.images.iter().position(|i| references(&i.texture) <= i.repos) }
    pub fn image(&self, i: usize) -> &Image { &self.images[i] }

    pub fn ecrit(&mut self, image: usize, rang: i64) -> Result<()> {
        unsafe {
            // Tampon neuf à chaque fois : gardé, il rendrait l'image précédente à l'encodeur logiciel (P-05).
            let tampon = MFCreateDXGISurfaceBuffer(&ID3D11Texture2D::IID, &self.images[image].texture, 0, false)?;
            tampon.SetCurrentLength(self.octets)?;
            let debut = rang * 10_000_000 / self.fps;
            self.envoie(Some(debut))?;
            let s = MFCreateSample()?;
            s.AddBuffer(&tampon)?;
            s.SetSampleTime(debut)?;
            s.SetSampleDuration((rang + 1) * 10_000_000 / self.fps - debut)?;
            self.attente = Some(s);
            Ok(())
        }
    }

    /// L'image gardée dure jusqu'à la suivante : sans cela, un rang sauté entre deux fragments décalerait la suite.
    fn envoie(&mut self, jusque: Option<i64>) -> Result<()> {
        let Some(s) = self.attente.take() else { return Ok(()) };
        unsafe {
            if let Some(fin) = jusque { s.SetSampleDuration(fin - s.GetSampleTime()?)?; }
            self.writer.WriteSample(0, &s)
        }
    }

    pub fn ecrit_son(&self, mix: &[f32], de: i64) -> Result<()> {
        unsafe {
            let octets = mix.len() * 2;
            let tampon = MFCreateMemoryBuffer(octets as u32)?;
            let mut p = std::ptr::null_mut();
            tampon.Lock(&mut p, None, None)?;
            for (vers, v) in std::slice::from_raw_parts_mut(p as *mut i16, mix.len()).iter_mut().zip(mix) { *vers = (v.clamp(-1.0, 1.0) * 32767.0) as i16; }
            tampon.Unlock()?;
            tampon.SetCurrentLength(octets as u32)?;
            let heure = |rang: i64| rang * 10_000_000 / CADENCE;
            let s = MFCreateSample()?;
            s.AddBuffer(&tampon)?;
            s.SetSampleTime(heure(de))?;
            s.SetSampleDuration(heure(de + mix.len() as i64 / 2) - heure(de))?;
            self.writer.WriteSample(1, &s)
        }
    }

    pub fn finit(mut self) -> Result<()> { self.envoie(None)?; unsafe { self.writer.Finalize() } }
}

/// Étapes choisies par le Sink Writer pour l'image, et présence d'un encodeur matériel parmi elles.
fn encodeur(writer: &IMFSinkWriter) -> Result<(String, bool)> {
    let ex: IMFSinkWriterEx = writer.cast()?;
    let (mut noms, mut materiel) = (vec![], false);
    for i in 0.. {
        let mut etape = None;
        if unsafe { ex.GetTransformForStream(0, i, None, &mut etape) }.is_err() { break }
        let texte = |cle| unsafe {
            let a = etape.as_ref()?.GetAttributes().ok()?;
            let mut t = [0u16; 256];
            let mut n = 0;
            a.GetString(cle, &mut t, Some(&mut n)).ok()?;
            (n > 0).then(|| String::from_utf16_lossy(&t[..n as usize]))
        };
        let dur = texte(&MFT_ENUM_HARDWARE_URL_Attribute).is_some();
        materiel |= dur;
        noms.push(format!("{}{}", texte(&MFT_FRIENDLY_NAME_Attribute).unwrap_or("MFT sans nom (Windows)".into()), if dur { " [matériel]" } else { "" }));
    }
    Ok((noms.join(" → "), materiel))
}
