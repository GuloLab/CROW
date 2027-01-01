//! Fichier vidéo en cours d'écriture : H.264, ou un autre codec pour un export, dans un MP4.
pub use super::mf::Files;
use super::{device::Device, mf, shared::{DRIVER, Session}};
use crate::{TICKS_PER_SECOND, options::{EncoderChoice, VideoCoding, VideoFormat}, rules::open_encoder, sound_track::RATE};
use crow_core::log;
use std::{io, mem::ManuallyDrop, path::Path, sync::PoisonError};
use windows::{Win32::{Graphics::{Direct3D11::*, Dxgi::Common::*}, Media::MediaFoundation::*}, core::*};

const FRAMES: usize = 13; // douze pour l'encodeur, sans perte avec ce nombre (P-05), et celle qui attend la suivante

/// Image de la vidéo en préparation, réutilisée une fois encodée. Une image RVB s'y dessine en deux plans.
pub struct Frame { pub(super) texture: ID3D11Texture2D, pub luma: ID3D11RenderTargetView, pub chroma: ID3D11RenderTargetView, idle: u32 }

/// Seul moyen de savoir si l'encodeur a rendu la texture.
fn references(texture: &ID3D11Texture2D) -> u32 {
    unsafe {
        let raw = texture.as_raw();
        let table = *(raw as *mut *const IUnknown_Vtbl);
        ((*table).AddRef)(raw);
        ((*table).Release)(raw)
    }
}

pub struct VideoFile {
    writer: ManuallyDrop<IMFSinkWriter>,
    frames: Vec<Frame>,
    waiting: Option<IMFSample>,
    sound: Option<u32>,
    length: u32,
    fps: i64,
    hardware: bool,
    _session: Session, // rendue après tout le reste
}

/// Ce que l'on écrit. Largeur et hauteur paires ; `sound` : ajouter une piste AAC, 48 kHz stéréo.
#[derive(Clone, Copy)]
pub struct Shape { pub width: i32, pub height: i32, pub fps: i32, pub coding: VideoCoding, pub sound: bool, pub fragmented: bool }

impl VideoFile {
    /// Avec l'encodeur de la carte graphique s'il est demandé et disponible, sinon avec celui de Windows.
    pub fn open(path: &Path, device: &Device, shape: &Shape, choice: EncoderChoice) -> io::Result<VideoFile> {
        open_encoder(choice, |hardware| {
            let file = VideoFile::new(path, device, shape, hardware).map_err(|e| {
                if hardware { log::info_numbers("Encodeur de la carte graphique refusé", &[e.code().0 as i64]); }
                mf::io(e)
            })?;
            let used = file.hardware;
            Ok((file, used))
        }).map(|f| f.0)
    }

    pub(super) fn new(path: &Path, device: &Device, shape: &Shape, hardware: bool) -> Result<VideoFile> {
        let session = Session::new()?;
        let _alone = DRIVER.lock().unwrap_or_else(PoisonError::into_inner);
        let Shape { width, height, fps, coding, sound, fragmented } = *shape;
        unsafe {
            let writer = mf::writer(path, fragmented, hardware, Some(&mf::manager(&device.d3d)?))?;
            let output = picture_type(match coding.format { VideoFormat::Hevc => &MFVideoFormat_HEVC, VideoFormat::Av1 => &MFVideoFormat_AV1, _ => &MFVideoFormat_H264 }, width, height, fps)?;
            output.SetUINT32(&MF_MT_AVG_BITRATE, coding.bits)?;
            output.SetUINT32(&MF_MT_MPEG2_PROFILE, if coding.format == VideoFormat::H264 { eAVEncH264VProfile_High.0 as u32 } else { 1 })?; // High, ou Main
            output.SetUINT32(&MF_MT_MAX_KEYFRAME_SPACING, 2 * fps as u32)?;
            let picture = writer.AddStream(&output)?;
            let options = mf::attributes()?;
            options.SetUINT32(&CODECAPI_AVEncMPVDefaultBPictureCount, 0)?; // les images B retardent la vidéo de deux images (P-05)
            if let Some(level) = coding.quality {
                options.SetUINT32(&CODECAPI_AVEncCommonRateControlMode, eAVEncCommonRateControlMode_Quality.0 as u32)?;
                options.SetUINT32(&CODECAPI_AVEncCommonQuality, level as u32)?;
            }
            writer.SetInputMediaType(picture, &picture_type(&MFVideoFormat_NV12, width, height, fps)?, &options)?;
            let sound = if sound { Some(add_sound(&writer, coding.sound_rate)?) } else { None };
            writer.BeginWriting()?;
            let frames = (0..FRAMES).map(|_| {
                let texture = device.texture(width as u32, height as u32, DXGI_FORMAT_NV12, None)?;
                let (luma, chroma) = (device.target(&texture, DXGI_FORMAT_R8_UNORM)?, device.target(&texture, DXGI_FORMAT_R8G8_UNORM)?);
                Ok(Frame { idle: references(&texture), texture, luma, chroma })
            }).collect::<Result<_>>()?;
            let hardware = hardware && is_hardware(&writer, picture);
            Ok(VideoFile { writer: ManuallyDrop::new(writer), frames, waiting: None, sound, length: (width * height * 3 / 2) as u32, fps: fps as i64, hardware, _session: session })
        }
    }

    /// L'encodeur de la carte graphique est utilisé.
    pub fn hardware(&self) -> bool { self.hardware }

    /// Rang d'une image libre à dessiner ; rien si toutes attendent l'encodeur.
    pub fn next(&self) -> Option<usize> { self.frames.iter().position(|f| references(&f.texture) <= f.idle) }
    pub fn frame(&self, which: usize) -> &Frame { &self.frames[which] }

    /// `index` : rang dans la vidéo ; un rang sauté prolonge l'image d'avant. `count` : nombre de rangs qu'elle couvre.
    pub fn write(&mut self, which: usize, index: i64, count: i64) -> Result<()> {
        #[cfg(test)]
        if self.hardware && index >= tests::BROKEN.with(|b| b.get()) { return Err(MF_E_HW_MFT_FAILED_START_STREAMING.into()); }
        unsafe {
            // Tampon neuf à chaque fois : gardé, il rendrait l'image précédente à l'encodeur logiciel (P-05).
            let buffer = MFCreateDXGISurfaceBuffer(&ID3D11Texture2D::IID, &self.frames[which].texture, 0, false)?;
            buffer.SetCurrentLength(self.length)?;
            let start = index * TICKS_PER_SECOND / self.fps;
            self.send(Some(start))?;
            let sample = MFCreateSample()?;
            sample.AddBuffer(&buffer)?;
            sample.SetSampleTime(start)?;
            sample.SetSampleDuration((index + count) * TICKS_PER_SECOND / self.fps - start)?;
            self.waiting = Some(sample);
            Ok(())
        }
    }

    /// Envoie l'image gardée. Elle dure jusqu'à la suivante : sans cela, un rang sauté entre deux fragments décalerait la suite.
    fn send(&mut self, until: Option<i64>) -> Result<()> {
        let Some(sample) = self.waiting.take() else { return Ok(()) };
        unsafe {
            if let Some(end) = until { sample.SetSampleDuration(end - sample.GetSampleTime()?)?; }
            self.writer.WriteSample(0, &sample)
        }
    }

    /// `mix` : gauche et droite alternées ; ce qui dépasse 1 est écrêté. `from` : rang du premier échantillon dans la vidéo. Les blocs se suivent sans trou.
    pub fn write_sound(&self, mix: &[f32], from: i64) -> Result<()> { self.sound.map_or(Ok(()), |stream| write_sound(&self.writer, stream, mix, from)) }

    /// Attend la fin de l'encodage et ferme le fichier.
    pub fn finish(mut self) -> Result<()> {
        self.send(None)?;
        unsafe { self.writer.Finalize() }
    }
}

impl Drop for VideoFile {
    fn drop(&mut self) {
        self.waiting = None;
        let _alone = DRIVER.lock().unwrap_or_else(PoisonError::into_inner);
        unsafe { ManuallyDrop::drop(&mut self.writer) };
    }
}

/// À demander d'avance, pendant le compte à rebours. Windows ouvre l'encodeur de la carte en une fraction de seconde : il suffit de charger Media Foundation.
pub fn warm_up(_width: i32, _height: i32) { let _ = Session::new(); }

/// `rate` en kbit/s : 96, 128, 160 ou 192, rien d'autre avec l'encodeur de Windows. Rend le rang de la piste.
fn add_sound(writer: &IMFSinkWriter, rate: i32) -> Result<u32> {
    unsafe {
        let stream = writer.AddStream(&sound_type(&MFAudioFormat_AAC, rate as u32 * 125)?)?;
        let pcm = sound_type(&MFAudioFormat_PCM, RATE as u32 * 4)?;
        pcm.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, 4)?;
        writer.SetInputMediaType(stream, &pcm, None)?;
        Ok(stream)
    }
}

/// Blocs de gauche et droite alternées ; ils se suivent sans trou.
fn write_sound(writer: &IMFSinkWriter, stream: u32, mix: &[f32], from: i64) -> Result<()> {
    let at = |rank: i64| rank * TICKS_PER_SECOND / RATE as i64;
    unsafe {
        let length = mix.len() as u32 * 2;
        let buffer = MFCreateMemoryBuffer(length)?;
        let mut data = std::ptr::null_mut();
        buffer.Lock(&mut data, None, None)?;
        for (i, v) in mix.iter().enumerate() { (data as *mut i16).add(i).write_unaligned((v.clamp(-1.0, 1.0) * i16::MAX as f32) as i16); }
        buffer.Unlock()?;
        buffer.SetCurrentLength(length)?;
        let sample = MFCreateSample()?;
        sample.AddBuffer(&buffer)?;
        sample.SetSampleTime(at(from))?;
        sample.SetSampleDuration(at(from + mix.len() as i64 / 2) - at(from))?;
        writer.WriteSample(stream, &sample)
    }
}

fn picture_type(format: &GUID, width: i32, height: i32, fps: i32) -> Result<IMFMediaType> {
    unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
        t.SetGUID(&MF_MT_SUBTYPE, format)?;
        for (key, a, b) in [(MF_MT_FRAME_SIZE, width, height), (MF_MT_FRAME_RATE, fps, 1), (MF_MT_PIXEL_ASPECT_RATIO, 1, 1)] { t.SetUINT64(&key, (a as u64) << 32 | b as u64)?; }
        // BT.709, dite dans le fichier : sans cela, les lecteurs devinent et les couleurs changent.
        for (key, v) in [(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0), (MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235.0), (MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709.0),
            (MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709.0), (MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709.0)] { t.SetUINT32(&key, v as u32)?; }
        Ok(t)
    }
}

fn sound_type(format: &GUID, bytes: u32) -> Result<IMFMediaType> {
    unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
        t.SetGUID(&MF_MT_SUBTYPE, format)?;
        for (key, v) in [(MF_MT_AUDIO_BITS_PER_SAMPLE, 16), (MF_MT_AUDIO_SAMPLES_PER_SECOND, RATE as u32), (MF_MT_AUDIO_NUM_CHANNELS, 2), (MF_MT_AUDIO_AVG_BYTES_PER_SECOND, bytes)] { t.SetUINT32(&key, v)?; }
        Ok(t)
    }
}

/// Un encodeur de carte graphique est parmi les étapes que Windows a choisies.
fn is_hardware(writer: &IMFSinkWriter, stream: u32) -> bool {
    let Ok(ex) = writer.cast::<IMFSinkWriterEx>() else { return false };
    (0..).map_while(|i| { let mut step = None; unsafe { ex.GetTransformForStream(stream, i, None, &mut step) }.ok().map(|()| step) })
        .flatten().any(|step| unsafe { step.GetAttributes().and_then(|a| a.GetStringLength(&MFT_ENUM_HARDWARE_URL_Attribute)) }.is_ok_and(|n| n > 0))
}

/// Le son seul, en M4A.
pub struct SoundFile(IMFSinkWriter, u32);
impl SoundFile {
    pub fn new(path: &Path, rate: i32) -> Result<SoundFile> {
        let writer = mf::writer(path, false, false, None)?;
        let stream = add_sound(&writer, rate)?;
        unsafe { writer.BeginWriting()? };
        Ok(SoundFile(writer, stream))
    }
    pub fn write(&self, mix: &[f32], from: i64) -> Result<()> { write_sound(&self.0, self.1, mix, from) }
    pub fn finish(self) -> Result<()> { unsafe { self.0.Finalize() } }
}

#[cfg(test)]
pub(super) mod tests {
    use std::cell::Cell;
    // Rang à partir duquel l'encodeur de la carte graphique refuse les images, pour essayer le repli.
    thread_local!(pub static BROKEN: Cell<i64> = const { Cell::new(i64::MAX) });
}
