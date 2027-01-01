//! Media Foundation : réglages, recopie et mesure d'un MP4. Ses objets ne passent pas d'un fil à l'autre.
use super::shared::Session;
use crate::lost::{Track, VideoFiles, placed};
use std::{io, path::Path};
use windows::{Win32::{Graphics::Direct3D11::ID3D11Device, Media::MediaFoundation::*, Storage::FileSystem::GetDiskFreeSpaceExW}, core::*};

/// Une erreur du disque garde son genre. Toute autre met en cause le contenu, ou l'encodeur : recommencer ne servirait à rien.
pub fn io(e: Error) -> io::Error {
    let code = e.code().0 as u32;
    if code >> 16 == 0x8007 { io::Error::from_raw_os_error((code & 0xFFFF) as i32) } else { io::Error::new(io::ErrorKind::InvalidData, e) }
}

pub fn attributes() -> Result<IMFAttributes> { super::device::made(|a| unsafe { MFCreateAttributes(a, 8) }) }

pub fn manager(device: &ID3D11Device) -> Result<IMFDXGIDeviceManager> {
    let mut token = 0;
    let manager = super::device::made(|m| unsafe { MFCreateDXGIDeviceManager(&mut token, m) })?;
    unsafe { manager.ResetDevice(device, token)? };
    Ok(manager)
}

/// `fragmented` : lisible même après un arrêt brutal (P-05) ; inutile si l'original existe encore.
pub fn writer(path: &Path, fragmented: bool, hardware: bool, manager: Option<&IMFDXGIDeviceManager>) -> Result<IMFSinkWriter> {
    unsafe {
        let a = attributes()?;
        a.SetUINT32(&MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, hardware as u32)?;
        a.SetUINT32(&MF_SINK_WRITER_DISABLE_THROTTLING, 1)?;
        if let Some(m) = manager { a.SetUnknown(&MF_SINK_WRITER_D3D_MANAGER, m)?; }
        a.SetGUID(&MF_TRANSCODE_CONTAINERTYPE, if fragmented { &MFTranscodeContainerType_FMPEG4 } else { &MFTranscodeContainerType_MPEG4 })?;
        MFCreateSinkWriterFromURL(&HSTRING::from(path), None, &a)
    }
}

/// `manager` : décoder avec cette carte graphique ; sinon, avec le processeur.
pub fn reader(path: &Path, manager: Option<&IMFDXGIDeviceManager>) -> Result<IMFSourceReader> {
    unsafe {
        let a = attributes()?;
        if let Some(m) = manager {
            a.SetUINT32(&MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1)?;
            a.SetUnknown(&MF_SOURCE_READER_D3D_MANAGER, m)?;
        }
        MFCreateSourceReaderFromURL(&HSTRING::from(path), &a)
    }
}

/// Choisit toutes les pistes ; rend leur nombre.
fn streams(reader: &IMFSourceReader) -> u32 {
    (0..).find(|s| unsafe { reader.GetNativeMediaType(*s, 0).and_then(|_| reader.SetStreamSelection(*s, true)) }.is_err()).unwrap_or(0)
}

/// Toutes les pistes, dans l'ordre du fichier, sans décoder.
fn samples(reader: &IMFSourceReader, streams: u32, mut each: impl FnMut(u32, &IMFSample) -> Result<()>) -> Result<()> {
    let (mut next, mut ended) = (vec![None; streams as usize], 0);
    while ended < streams {
        let (mut stream, mut state, mut sample) = (0, 0, None);
        unsafe {
            reader.ReadSample(MF_SOURCE_READER_ANY_STREAM.0 as u32, 0, Some(&mut stream), Some(&mut state), None, Some(&mut sample))?;
            if let Some(sample) = sample && let Some(next) = next.get_mut(stream as usize) {
                let time = placed(sample.GetSampleTime()?, *next);
                sample.SetSampleTime(time)?;
                *next = Some(time + sample.GetSampleDuration()?);
                each(stream, &sample)?;
            }
        }
        if state & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0 { ended += 1; }
    }
    Ok(())
}

/// Ce que Windows sait faire d'un fichier vidéo.
pub struct Files;

impl VideoFiles for Files {
    fn free(&self, folder: &Path) -> u64 {
        let mut free = u64::MAX;
        match unsafe { GetDiskFreeSpaceExW(&HSTRING::from(folder.join("").as_path()), Some(&mut free), None, None) } { Ok(()) => free, Err(_) => u64::MAX }
    }

    fn remux(&self, from: &Path, to: &Path) -> io::Result<()> {
        let copy = || unsafe {
            let _session = Session::new()?;
            let (reader, writer) = (reader(from, None)?, writer(to, false, false, None)?);
            let count = streams(&reader);
            for s in 0..count {
                let kind = reader.GetNativeMediaType(s, 0)?;
                writer.SetInputMediaType(writer.AddStream(&kind)?, &kind, None)?;
            }
            writer.BeginWriting()?;
            samples(&reader, count, |stream, sample| writer.WriteSample(stream, sample))?;
            writer.Finalize()
        };
        copy().map_err(io)
    }

    fn measure(&self, path: &Path) -> io::Result<Vec<Track>> {
        let read = || unsafe {
            let _session = Session::new()?;
            let reader = reader(path, None)?;
            let mut all = vec![Track::default(); streams(&reader) as usize];
            samples(&reader, all.len() as u32, |stream, sample| {
                let t = &mut all[stream as usize];
                (t.count, t.end) = (t.count + 1, t.end.max(sample.GetSampleTime()? + sample.GetSampleDuration()?));
                Ok(())
            })?;
            if reader.GetNativeMediaType(0, 0)?.GetGUID(&MF_MT_MAJOR_TYPE)? != MFMediaType_Video { all.reverse(); } // Windows numérote parfois le son d'abord
            Ok(all)
        };
        read().map_err(io)
    }
}
