//! Relit une vidéo image par image, pour les essais et les mesures.
use std::path::Path;
use windows::{Win32::{Media::MediaFoundation::*, System::Com::*}, core::*};

const PICTURE: u32 = MF_SOURCE_READER_FIRST_VIDEO_STREAM.0 as u32;
const SOUND: u32 = MF_SOURCE_READER_FIRST_AUDIO_STREAM.0 as u32;

/// Une image décodée, en NV12. `pitch` et `rows` : taille codée, multiple de 16.
pub struct Picture<'a> { pub bytes: &'a [u8], pub pitch: usize, pub rows: usize, pub time: i64, pub length: i64 }

impl Picture<'_> {
    /// Luminance et couleur de ce pixel.
    pub fn at(&self, x: usize, y: usize) -> [u8; 3] {
        let uv = self.pitch * self.rows + y / 2 * self.pitch + x / 2 * 2;
        [self.bytes[y * self.pitch + x], self.bytes[uv], self.bytes[uv + 1]]
    }
    /// Fichier image, du bas vers le haut comme le veut ce format.
    pub fn bmp(&self) -> Vec<u8> {
        let size = (self.pitch * self.rows * 4) as u32;
        let mut out = b"BM".to_vec();
        for v in [54 + size, 0, 54, 40, self.pitch as u32, self.rows as u32, 32 << 16 | 1, 0, size, 0, 0, 0, 0] { out.extend(v.to_le_bytes()); }
        for (x, y) in (0..self.rows).rev().flat_map(|y| (0..self.pitch).map(move |x| (x, y))) {
            let [l, u, v] = self.at(x, y).map(f32::from);
            let (l, u, v) = ((l - 16.0) * 1.1644, u - 128.0, v - 128.0);
            out.extend([l + 2.1124 * u, l - 0.2132 * u - 0.5329 * v, l + 1.7927 * v, 255.0].map(|c| c.round() as u8));
        }
        out
    }
    /// Le numéro du faux écran, en vingt carrés de 32 pixels ; `offset` : où il commence.
    pub fn number(&self, (x, y): (usize, usize)) -> i64 {
        // Moyenne du centre de chaque carré : la compression abîme les bords.
        (0..20).filter(|b| (0..64).map(|i| self.at(x + b * 32 + 12 + i % 8, y + 12 + i / 8)[0] as u32).sum::<u32>() > 64 * 126).map(|b| 1i64 << b).sum()
    }
}

/// Octets, heure et durée de chaque échantillon décodé.
fn read(path: &Path, stream: u32, kind: &IMFMediaType, mut each: impl FnMut(&IMFSourceReader, &[u8], i64, i64)) -> Result<()> {
    unsafe {
        let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
        MFStartup(MF_VERSION, MFSTARTUP_FULL)?; // jamais rendu : un essai s'arrête avec son programme
        let reader = MFCreateSourceReaderFromURL(&HSTRING::from(path), None)?;
        reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS.0 as u32, false)?;
        reader.SetStreamSelection(stream, true)?;
        reader.SetCurrentMediaType(stream, None, kind)?;
        loop {
            let (mut state, mut time, mut sample) = (0, 0, None);
            reader.ReadSample(stream, 0, None, Some(&mut state), Some(&mut time), Some(&mut sample))?;
            if let Some(sample) = sample {
                let buffer = sample.ConvertToContiguousBuffer()?;
                let (mut data, mut length) = (std::ptr::null_mut(), 0);
                buffer.Lock(&mut data, None, Some(&mut length))?;
                each(&reader, std::slice::from_raw_parts(data, length as usize), time, sample.GetSampleDuration()?);
                buffer.Unlock()?;
            }
            if state & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0 { return Ok(()); }
        }
    }
}

pub fn pictures(path: &Path, mut each: impl FnMut(Picture)) -> Result<()> {
    let kind = unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
        t.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12)?;
        t
    };
    let mut size = None;
    read(path, PICTURE, &kind, |reader, bytes, time, length| {
        // La taille codée n'est connue qu'à la première image.
        let (pitch, rows) = *size.get_or_insert_with(|| unsafe {
            let about = reader.GetCurrentMediaType(PICTURE).unwrap();
            assert_eq!(about.GetUINT32(&MF_MT_YUV_MATRIX).unwrap(), MFVideoTransferMatrix_BT709.0 as u32); // annoncée aux lecteurs
            let size = about.GetUINT64(&MF_MT_FRAME_SIZE).unwrap();
            ((size >> 32) as usize, size as u32 as usize)
        });
        each(Picture { bytes, pitch, rows, time, length });
    })
}

/// Début du son, en unités de 100 ns, et voie de gauche.
pub fn sound(path: &Path) -> Result<(i64, Vec<f32>)> {
    let kind = unsafe {
        let t = MFCreateMediaType()?;
        t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
        t.SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_PCM)?;
        t.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)?;
        t
    };
    let (mut start, mut all) = (None, vec![]);
    read(path, SOUND, &kind, |_, bytes, time, _| {
        start.get_or_insert(time);
        all.extend(bytes.as_chunks::<4>().0.iter().map(|s| i16::from_le_bytes([s[0], s[1]]) as f32 / 32768.0));
    })?;
    Ok((start.unwrap_or(0), all))
}

/// Débuts des bips, en millisecondes.
pub fn beeps((start, samples): &(i64, Vec<f32>)) -> Vec<f64> {
    let (mut all, mut loud) = (vec![], f64::MIN);
    for (i, _) in samples.iter().enumerate().filter(|(_, s)| s.abs() > 0.05) {
        let at = *start as f64 / 1e4 + i as f64 / 48.0;
        if at - loud > 100.0 { all.push(at); }
        loud = at;
    }
    all
}
