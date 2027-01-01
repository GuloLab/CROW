//! Lire une vidéo : ce qu'elle contient, ses images une à une, son son.
use super::{mf::attributes, shared::*};
use crate::{cut::{FrameRange, VideoCut}, options::TICKS_PER_SECOND, rules::{self, VideoInfo}, sound_track::RATE};
use std::{io, path::Path};
use windows::{Win32::{Graphics::{Direct3D11::*, Dxgi::Common::DXGI_FORMAT_NV12}, Media::MediaFoundation::*, System::Com::StructuredStorage::PROPVARIANT}, core::Interface};

pub(super) const IMAGE: u32 = MF_SOURCE_READER_FIRST_VIDEO_STREAM.0 as u32;
pub(super) const SOUND: u32 = MF_SOURCE_READER_FIRST_AUDIO_STREAM.0 as u32;

/// Un MP4 dont seule cette piste est lue. `manager` : décoder avec cette carte graphique ; sinon, avec le processeur.
pub(super) fn open(path: &Path, track: u32, manager: Option<&IMFDXGIDeviceManager>) -> io::Result<IMFSourceReader> {
    unsafe {
        let a = attributes()?;
        if let Some(m) = manager { a.SetUINT32(&MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1)?; a.SetUnknown(&MF_SOURCE_READER_D3D_MANAGER, m)?; }
        let reader = MFCreateSourceReaderFromURL(&url(path)?, &a)?;
        reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS.0 as u32, false)?;
        reader.SetStreamSelection(track, true)?;
        Ok(reader)
    }
}

fn go(reader: &IMFSourceReader, time: i64) -> io::Result<()> { unsafe { Ok(reader.SetCurrentPosition(&windows::core::GUID::zeroed(), &PROPVARIANT::from(time))?) } }

pub(super) struct Next { pub sample: Option<IMFSample>, pub time: i64, changed: bool, pub ended: bool }
pub(super) fn next(reader: &IMFSourceReader, track: u32) -> io::Result<Next> {
    let (mut flags, mut time, mut sample) = (0, 0, None);
    unsafe { reader.ReadSample(track, 0, None, Some(&mut flags), Some(&mut time), Some(&mut sample))?; }
    let has = |f: MF_SOURCE_READER_FLAG| flags & f.0 as u32 != 0;
    if has(MF_SOURCE_READERF_ERROR) { return Err(io::ErrorKind::InvalidData.into()); }
    Ok(Next { sample, time, changed: has(MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED), ended: has(MF_SOURCE_READERF_ENDOFSTREAM) })
}

fn pair(kind: &IMFMediaType, of: &windows::core::GUID) -> io::Result<(u32, u32)> { let v = unsafe { kind.GetUINT64(of)? }; Ok(((v >> 32) as u32, v as u32)) }

/// Ce que contient une vidéo, sans la décoder. Erreur si elle est illisible, ou sans image.
pub fn about(path: &Path) -> io::Result<VideoInfo> {
    let _session = Session::new()?;
    let reader = open(path, IMAGE, None)?;
    let kind = unsafe { reader.GetNativeMediaType(IMAGE, 0)? };
    let ((width, height), (rate, scale)) = (pair(&kind, &MF_MT_FRAME_SIZE)?, pair(&kind, &MF_MT_FRAME_RATE)?);
    let fps = (rate as f64 / scale.max(1) as f64).round_ties_even().max(1.0) as i32;
    let frames = (end(&reader)? as f64 * fps as f64 / TICKS_PER_SECOND as f64).round_ties_even() as i32;
    if frames <= 0 || width < 2 || height < 2 { return Err(io::Error::new(io::ErrorKind::InvalidData, "Vidéo sans image.")); }
    let (width, height) = shown(&kind, width as i32, height as i32);
    let has_sound = open(path, SOUND, None).and_then(|r| next(&r, SOUND)).is_ok_and(|n| n.sample.is_some());
    Ok(VideoInfo { path: path.into(), width, height, fps, frames, has_sound })
}

/// Fin de la dernière image. La durée annoncée compte aussi le son, ou se trompe d'une seconde dans un fichier fragmenté : elle dit seulement d'où lire.
fn end(reader: &IMFSourceReader) -> io::Result<i64> {
    const NEAR: i64 = 5 * TICKS_PER_SECOND;
    let said = unsafe { reader.GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE.0 as u32, &MF_PD_DURATION) }.ok().and_then(|v| u64::try_from(&v).ok()).unwrap_or(0) as i64;
    let last = |from: i64| -> io::Result<i64> {
        go(reader, from)?;
        let mut end = 0;
        loop {
            let n = next(reader, IMAGE)?;
            if let Some(s) = &n.sample { end = end.max(n.time + unsafe { s.GetSampleDuration() }.unwrap_or(0)); }
            if n.ended { return Ok(end); }
        }
    };
    if said > NEAR && let end @ 1.. = last(said - NEAR)? { return Ok(end); }
    last(0)
}

/// En HEVC, Windows annonce la taille codée, multiple de 16 ; la partie à montrer est dite à part.
fn shown(kind: &IMFMediaType, width: i32, height: i32) -> (i32, i32) {
    let mut area = [0u8; size_of::<MFVideoArea>()]; // décalages sur 8 octets, puis largeur et hauteur
    if unsafe { kind.GetBlob(&MF_MT_MINIMUM_DISPLAY_APERTURE, &mut area, None) }.is_err() { return (width, height); }
    let side = |at: usize| i32::from_le_bytes([area[at], area[at + 1], area[at + 2], area[at + 3]]);
    let (w, h) = (side(8), side(12));
    if w > 1 && w <= width && h > 1 && h <= height { (w, h) } else { (width, height) }
}

/// Une image décodée, sur la carte graphique ou en mémoire.
pub struct Picture { pub(super) sample: IMFSample, pub(super) pitch: i32, rows: i32 } // taille codée, multiple de 16

/// Images d'une vidéo, dans l'ordre, chacune avec son rang. Elle dure jusqu'à la suivante.
pub struct Pictures { reader: IMFSourceReader, video: VideoInfo, pitch: i32, rows: i32 }

impl Pictures {
    pub fn open(video: &VideoInfo, manager: Option<&IMFDXGIDeviceManager>) -> io::Result<Pictures> {
        let reader = open(&video.path, IMAGE, manager)?;
        unsafe { reader.SetCurrentMediaType(IMAGE, None, &kind(&MFMediaType_Video, &MFVideoFormat_NV12)?)?; }
        Ok(Pictures { reader, video: video.clone(), pitch: 0, rows: 0 })
    }

    /// Reprend à l'image complète qui précède celle-ci.
    pub fn seek(&mut self, frame: i32) -> io::Result<()> { go(&self.reader, self.video.time_of(frame)) }

    /// Aucune après la dernière.
    pub fn read(&mut self) -> io::Result<Option<(Picture, i32)>> {
        loop {
            let n = next(&self.reader, IMAGE)?;
            let Some(sample) = n.sample else { if n.ended { return Ok(None); } continue };
            if self.pitch == 0 || n.changed {
                let (w, h) = pair(&unsafe { self.reader.GetCurrentMediaType(IMAGE)? }, &MF_MT_FRAME_SIZE)?;
                (self.pitch, self.rows) = (w as i32, h as i32);
            }
            let rank = (n.time as f64 * self.video.fps as f64 / TICKS_PER_SECOND as f64).round_ties_even() as i32;
            return Ok(Some((Picture { sample, pitch: self.pitch, rows: self.rows }, rank)));
        }
    }

    /// Images gardées, et les rangs qu'elles couvrent dans la vidéo découpée.
    pub fn kept(&mut self, cut: &VideoCut, mut each: impl FnMut(&Picture, FrameRange) -> io::Result<()>) -> io::Result<()> {
        let mut before = 0; // images gardées avant ce passage
        for range in cut.kept() {
            self.seek(range.from)?;
            let (mut held, mut since) = (None, 0);
            loop {
                let next = self.read()?;
                let rank = next.as_ref().map_or(range.to, |n| n.1);
                // Une image dure jusqu'à la suivante : on ne l'écrit donc qu'en la connaissant.
                if let (Some(picture), Some(at)) = (&held, rules::ranks(before, range, since, rank)) { each(picture, at)?; }
                let Some((picture, _)) = next.filter(|_| rank < range.to) else { break };
                (held, since) = (Some(picture), rank);
            }
            before += range.count();
        }
        Ok(())
    }
}

/// Dépose des images décodées dans une image NV12 que la carte graphique sait lire.
pub struct Easel { pub whole: ID3D11Texture2D, upload: Option<ID3D11Texture2D>, width: i32, height: i32 }

impl Easel {
    pub fn new(gpu: &Gpu, video: &VideoInfo) -> io::Result<Easel> {
        let (width, height) = (video.width & !1, video.height & !1);
        Ok(Easel { whole: gpu.texture(width, height, DXGI_FORMAT_NV12, Use::Drawn)?, upload: None, width, height })
    }
    pub fn take(&mut self, gpu: &Gpu, picture: &Picture) -> io::Result<()> { let to = self.whole.clone(); self.put(gpu, picture, &to) }

    pub fn put(&mut self, gpu: &Gpu, picture: &Picture, to: &ID3D11Texture2D) -> io::Result<()> {
        let (w, h) = (self.width as usize, self.height as usize);
        let part = D3D11_BOX { left: 0, top: 0, front: 0, right: w as u32, bottom: h as u32, back: 1 };
        unsafe {
            if let Ok(shared) = picture.sample.GetBufferByIndex(0).and_then(|b| b.cast::<IMFDXGIBuffer>()) {
                let mut from: Option<ID3D11Texture2D> = None;
                shared.GetResource(&ID3D11Texture2D::IID, &raw mut from as _)?;
                gpu.context.CopySubresourceRegion(to, 0, 0, 0, 0, &from.ok_or_else(missing)?, shared.GetSubresourceIndex()?, Some(&part));
                return Ok(());
            }
        }
        if self.upload.is_none() { self.upload = Some(gpu.texture(self.width, self.height, DXGI_FORMAT_NV12, Use::Written)?); }
        let upload = self.upload.as_ref().expect("créée");
        let (pitch, rows) = (picture.pitch as usize, picture.rows as usize);
        bytes(&picture.sample, |from| {
            if !rules::picture_fits(from.len() as i64, picture.pitch, picture.rows, self.width, self.height) { return Err(io::Error::new(io::ErrorKind::InvalidData, "Image plus petite qu'annoncé.")); }
            gpu.lines(upload, self.height * 3 / 2, true, |lines, step| for y in 0..h * 3 / 2 {
                let line = if y < h { y } else { rows + y - h } * pitch;
                lines[y * step..][..w].copy_from_slice(&from[line..][..w]);
            })
        })??;
        unsafe { gpu.context.CopySubresourceRegion(to, 0, 0, 0, 0, upload, 0, Some(&part)); }
        Ok(())
    }
}

type Blocks = Box<dyn Iterator<Item = io::Result<(i64, Vec<f32>)>>>;

/// Son gardé, bout à bout, en morceaux de gauche et droite alternées, 48 kHz. Il finit avec l'image.
pub fn sound(video: &VideoInfo, cut: &VideoCut) -> io::Result<impl Iterator<Item = io::Result<Vec<f32>>> + use<>> {
    let reader = open(&video.path, SOUND, None)?;
    unsafe {
        let t = kind(&MFMediaType_Audio, &MFAudioFormat_Float)?;
        for (key, v) in [(MF_MT_AUDIO_SAMPLES_PER_SECOND, RATE as u32), (MF_MT_AUDIO_NUM_CHANNELS, 2), (MF_MT_AUDIO_BITS_PER_SAMPLE, 32)] { t.SetUINT32(&key, v)?; }
        reader.SetCurrentMediaType(SOUND, None, &t)?;
    }
    Ok(rules::kept_sound(video, cut, move |from| -> Blocks {
        if let Err(e) = go(&reader, from * TICKS_PER_SECOND / RATE as i64) { return Box::new(std::iter::once(Err(e))); }
        let (reader, mut over) = (reader.clone(), false);
        Box::new(std::iter::from_fn(move || {
            while !over {
                let n = match next(&reader, SOUND) { Ok(n) => n, Err(e) => { over = true; return Some(Err(e)); } };
                over = n.ended;
                let Some(s) = n.sample else { continue };
                let at = (n.time as f64 * RATE as f64 / TICKS_PER_SECOND as f64).round_ties_even() as i64;
                return Some(bytes(&s, |b| (at, b.as_chunks::<4>().0.iter().map(|v| f32::from_le_bytes(*v)).collect())));
            }
            None
        }))
    }))
}
