//! Écrit la vidéo découpée dans un nouveau fichier : MP4, GIF ou son seul (REC-08, REC-09, REC-12). L'original n'est que lu.
use super::{file::{Pixels, Shape, VideoFile}, reader::{self, Pictures}};
use crate::{cut::VideoCut, gif::GifWriter, options::{EncoderChoice, VideoCoding, VideoExportOptions, VideoFormat}, rules::{self, ExportError, VideoInfo}, sound_track::RATE};
use crow_core::{Guid, log};
use std::{fs::{self, File}, io::{self, BufWriter}, os::unix::fs::DirBuilderExt, path::Path, sync::atomic::{AtomicBool, Ordering::Relaxed}, thread, time::{Duration, Instant}};

/// Avancement, de 0 à 1 ; il recommence si le fichier est réécrit plus léger, ou par un autre encodeur.
pub type Progress<'a> = &'a mut dyn FnMut(f64);

/// `stop` : arrête l'export, qui rend alors `ErrorKind::Interrupted`.
pub fn to(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, progress: Progress, stop: &AtomicBool) -> Result<(), ExportError> {
    rules::export(video, cut, path, options, |path, bits| make(video, cut, path, options, bits, progress, stop))
}

/// Taille probable du fichier, d'après de vrais extraits encodés dans le dossier provisoire. Une erreur : cet ordinateur ne sait pas écrire ce fichier.
pub fn estimate(video: &VideoInfo, cut: &VideoCut, options: &VideoExportOptions, stop: &AtomicBool) -> Result<u64, ExportError> {
    let folder = std::env::temp_dir().join(format!("crow-{}", Guid::new()));
    fs::DirBuilder::new().mode(0o700).create(&folder)?; // commun à tous les comptes : ces extraits ne sont que pour celui-ci
    let found = rules::estimate(video, cut, options, &folder, |part, path, bits| make(video, part, path, options, bits, &mut |_| {}, stop));
    let _ = fs::remove_dir_all(&folder);
    found
}

/// Vrai si cet encodeur a su écrire quelques images. Prend un instant la première fois.
pub fn works(format: VideoFormat, hardware: bool) -> bool {
    rules::works(format, hardware, || attempt(format, hardware).inspect_err(|e| log::error("Encodeur écarté", e)).is_ok())
}

/// Trois images, nulle part ailleurs que dans un fichier provisoire.
fn attempt(format: VideoFormat, hardware: bool) -> io::Result<()> {
    let path = std::env::temp_dir().join(format!("crow-{}.mp4", Guid::new()));
    let shape = Shape { width: 640, height: 360, fps: 30, coding: VideoCoding { format, bits: 1_000_000, quality: None, sound_rate: 192 }, sound: false, fragmented: false, pixels: Pixels::I420 };
    let done = VideoFile::open(&path, &shape, if hardware { EncoderChoice::Hardware } else { EncoderChoice::Software }).and_then(|file| {
        for i in 0..3 { file.write(&[0; 640 * 360 * 3 / 2], i, 1)?; }
        file.finish()
    });
    let _ = fs::remove_file(&path);
    done
}

fn go_on(stop: &AtomicBool) -> io::Result<()> { if stop.load(Relaxed) { Err(io::ErrorKind::Interrupted.into()) } else { Ok(()) } }

fn make(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, bits: u32, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let coding = rules::coding(options, bits);
    match options.format {
        VideoFormat::Gif => gif(video, cut, path, options, progress, stop),
        VideoFormat::Sound => listen(video, cut, path, &coding, progress, stop),
        _ => film(video, cut, path, options, coding, progress, stop),
    }
}

/// Réencodée : une vidéo ne peut être coupée telle quelle que toutes les deux secondes.
fn film(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, coding: VideoCoding, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let ((width, height), fps, sounds) = (options.size_of(video), options.fps_of(video), options.has_sound(video));
    let mut pictures = Pictures::open(video, "I420", width, height)?;
    let file = VideoFile::open(path, &Shape { width, height, fps, coding, sound: sounds, fragmented: false, pixels: Pixels::I420 }, options.encoder)?;
    let mut sound = if sounds { Some(reader::sound(video, cut)?) } else { None };
    let (mut next, mut heard, all, mut pixels) = (0, 0, cut.kept_frames(), vec![]); // rang de la prochaine image écrite, et du prochain échantillon
    let mut hear = |until: i64| -> io::Result<()> {
        while heard < until && let Some(piece) = sound.as_mut().and_then(Iterator::next) { let piece = piece?; file.write_sound(&piece, heard)?; heard += piece.len() as i64 / 2; }
        Ok(())
    };
    pictures.kept(cut, |picture, at| {
        go_on(stop)?;
        let count = rules::covered(next, at.to, video.fps, fps);
        if count > 0 {
            let since = Instant::now();
            while !file.takes()? { // l'encodeur rattrape son retard
                go_on(stop)?;
                if since.elapsed() > Duration::from_secs(30) { return Err(io::ErrorKind::TimedOut.into()); }
                thread::sleep(Duration::from_millis(1));
            }
            pixels.resize(picture.len(), 0);
            picture.copy_to(&mut pixels)?;
            file.write(&pixels, next as i64, count as i64)?;
            next += count;
        }
        hear(at.to as i64 * RATE as i64 / video.fps as i64)?;
        progress(at.to as f64 / all as f64);
        Ok(())
    })?;
    hear(i64::MAX)?;
    file.finish()
}

/// Le son seul, en M4A.
fn listen(video: &VideoInfo, cut: &VideoCut, path: &Path, coding: &VideoCoding, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let file = VideoFile::sound_only(path, coding.sound_rate)?;
    let (mut heard, all) = (0, (cut.kept_frames() as i64 * RATE as i64 / video.fps as i64).max(1));
    for piece in reader::sound(video, cut)? {
        go_on(stop)?;
        let piece = piece?;
        file.write_sound(&piece, heard)?;
        heard += piece.len() as i64 / 2;
        progress((heard as f64 / all as f64).min(1.0));
    }
    file.finish()
}

fn gif(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let ((width, height), fps) = (options.size_of(video), options.fps_of(video));
    let mut pictures = Pictures::open(video, "BGRx", width, height)?;
    let mut file = GifWriter::new(BufWriter::new(File::create(path)?), width, height, options.gif_loop);
    let (mut next, all) = (0, cut.kept_frames()); // rang de la prochaine image du GIF
    let mut bytes = vec![0; width as usize * height as usize * 4];
    pictures.kept(cut, |picture, at| {
        go_on(stop)?;
        let count = rules::covered(next, at.to, video.fps, fps);
        if count > 0 {
            picture.copy_to(&mut bytes)?;
            let pixels: Vec<u32> = bytes.as_chunks::<4>().0.iter().map(|p| u32::from_le_bytes(*p) | 0xFF00_0000).collect();
            file.add(&pixels, next * 100 / fps)?;
            next += count;
        }
        progress(at.to as f64 / all as f64);
        Ok(())
    })?;
    file.finish((all as i64 * 100 / video.fps as i64) as i32)?;
    Ok(())
}
