//! Écrit la vidéo découpée dans un nouveau fichier : MP4, GIF ou son seul (REC-08, REC-09, REC-12). L'original n'est que lu.
use super::{file::{Shape, SoundFile, VideoFile}, reader::{self, Easel, Pictures}, scaler::{Canvas, Scaler}, shared::*};
use crate::{cut::VideoCut, gif::GifWriter, options::{EncoderChoice, VideoCoding, VideoExportOptions, VideoFormat}, rules::{self, ExportError, VideoInfo}, sound_track::RATE};
use crow_core::{Guid, log};
use std::{fs::{self, File}, io::{self, BufWriter}, path::Path, sync::atomic::{AtomicBool, Ordering::Relaxed}, thread, time::{Duration, Instant}};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM;

/// Avancement, de 0 à 1 ; il recommence si le fichier est réécrit plus léger, ou par l'encodeur de Windows.
pub type Progress<'a> = &'a mut dyn FnMut(f64);

/// `stop` : arrête l'export, qui rend alors `ErrorKind::Interrupted`.
pub fn to(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, progress: Progress, stop: &AtomicBool) -> Result<(), ExportError> {
    let _session = Session::new().map_err(io::Error::from)?;
    rules::export(video, cut, path, options, |path, bits| make(video, cut, path, options, bits, progress, stop))
}

/// Taille probable du fichier, d'après de vrais extraits encodés dans le dossier provisoire. Une erreur : cet ordinateur ne sait pas écrire ce fichier.
pub fn estimate(video: &VideoInfo, cut: &VideoCut, options: &VideoExportOptions, stop: &AtomicBool) -> Result<u64, ExportError> {
    let _session = Session::new().map_err(io::Error::from)?;
    rules::estimate(video, cut, options, &std::env::temp_dir(), |part, path, bits| make(video, part, path, options, bits, &mut |_| {}, stop))
}

/// Vrai si cet encodeur a su écrire quelques images. Prend un instant la première fois.
pub fn works(format: VideoFormat, hardware: bool) -> bool {
    rules::works(format, hardware, || attempt(format, hardware).inspect_err(|e| { log::info_numbers("Encodeur écarté : format, carte graphique", &[format as i64, hardware as i64]); log::error("Encodeur écarté", e); }).is_ok())
}

/// Trois images, nulle part ailleurs que dans un fichier provisoire.
pub fn attempt(format: VideoFormat, hardware: bool) -> io::Result<()> {
    let _session = Session::new()?;
    let path = std::env::temp_dir().join(format!("crow-{}.mp4", Guid::new()));
    let done = (|| {
        let gpu = Gpu::new()?;
        let mut file = VideoFile::new(&path, &gpu, &Shape { width: 640, height: 360, fps: 30, coding: VideoCoding { format, bits: 1_000_000, quality: None, sound_rate: 192 }, sound: false, fragmented: false }, hardware)?;
        if hardware && !file.hardware() { return Err(no_hardware()); }
        for i in 0..3 { let free = wait_free(&file, &AtomicBool::new(false))?; file.write(free, i, 1)?; }
        Ok(file.finish()?)
    })();
    let _ = fs::remove_file(&path);
    done
}

fn no_hardware() -> io::Error { io::Error::new(io::ErrorKind::Unsupported, "Aucun encodeur de carte graphique.") }
fn go_on(stop: &AtomicBool) -> io::Result<()> { if stop.load(Relaxed) { Err(io::ErrorKind::Interrupted.into()) } else { Ok(()) } }

/// L'encodeur rattrape son retard.
fn wait_free(file: &VideoFile, stop: &AtomicBool) -> io::Result<usize> {
    let since = Instant::now();
    loop {
        if let Some(i) = file.next() { return Ok(i); }
        go_on(stop)?;
        if since.elapsed() > Duration::from_secs(30) { return Err(io::ErrorKind::TimedOut.into()); }
        thread::sleep(Duration::from_millis(1));
    }
}

fn make(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, bits: u32, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let coding = rules::coding(options, bits);
    match options.format {
        VideoFormat::Gif => gif(video, cut, path, options, progress, stop),
        VideoFormat::Sound => listen(video, cut, path, &coding, progress, stop),
        // Un encodeur de carte graphique peut s'ouvrir, puis refuser ses premières images : tout le fichier est alors repris par celui de Windows, décodage compris.
        _ => rules::open_encoder(options.encoder, |hardware| {
            if !hardware && path.exists() { fs::remove_file(path)?; }
            let used = film(video, cut, path, options, &coding, hardware, progress, stop);
            if let Err(e) = &used && hardware && e.kind() != io::ErrorKind::Interrupted { log::error("Encodeur de la carte graphique", e); }
            used.map(|used| ((), used))
        }).map(|_| ()),
    }
}

/// Réencodée : une vidéo ne peut être coupée telle quelle que toutes les deux secondes. Rend faux si la carte graphique n'a pas servi.
#[allow(clippy::too_many_arguments)]
fn film(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, coding: &VideoCoding, hardware: bool, progress: Progress, stop: &AtomicBool) -> io::Result<bool> {
    let ((width, height), fps, sounds) = (options.size_of(video), options.fps_of(video), options.has_sound(video));
    let gpu = Gpu::new()?;
    let manager = hardware.then(|| gpu.manager()).transpose()?;
    let mut pictures = Pictures::open(video, manager.as_ref())?;
    let mut file = VideoFile::new(path, &gpu, &Shape { width, height, fps, coding: *coding, sound: sounds, fragmented: false }, hardware)?;
    let used = file.hardware();
    if options.encoder == EncoderChoice::Hardware && !used { return Ok(false); }
    let mut easel = Easel::new(&gpu, video)?;
    let scaler = if (width, height) == (video.width & !1, video.height & !1) { None } else { Some(Scaler::new(&gpu, &easel.whole)?) };
    let mut sound = if sounds { Some(reader::sound(video, cut)?) } else { None };
    let (mut next, mut heard, all) = (0, 0, cut.kept_frames()); // rang de la prochaine image écrite, et du prochain échantillon
    let mut hear = |file: &VideoFile, until: i64| -> io::Result<()> {
        while heard < until && let Some(piece) = sound.as_mut().and_then(Iterator::next) { let piece = piece?; file.write_sound(&piece, heard)?; heard += piece.len() as i64 / 2; }
        Ok(())
    };
    pictures.kept(cut, |picture, at| {
        go_on(stop)?;
        let count = rules::covered(next, at.to, video.fps, fps);
        if count > 0 {
            #[cfg(test)]
            super::video_tests::fail(hardware, next)?;
            let free = wait_free(&file, stop)?;
            let frame = file.frame(free);
            match &scaler {
                None => easel.put(&gpu, picture, &frame.texture)?,
                Some(s) => { easel.take(&gpu, picture)?; s.same(&gpu, &frame.luma, &frame.chroma, width, height); }
            }
            file.write(free, next as i64, count as i64)?;
            next += count;
        }
        hear(&file, at.to as i64 * RATE as i64 / video.fps as i64)?;
        progress(at.to as f64 / all as f64);
        Ok(())
    })?;
    hear(&file, i64::MAX)?;
    file.finish()?;
    Ok(used)
}

/// Le son seul, en M4A.
fn listen(video: &VideoInfo, cut: &VideoCut, path: &Path, coding: &VideoCoding, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let file = SoundFile::new(path, coding.sound_rate)?;
    let (mut heard, all) = (0, (cut.kept_frames() as i64 * RATE as i64 / video.fps as i64).max(1));
    for piece in reader::sound(video, cut)? {
        go_on(stop)?;
        let piece = piece?;
        file.write(&piece, heard)?;
        heard += piece.len() as i64 / 2;
        progress((heard as f64 / all as f64).min(1.0));
    }
    Ok(file.finish()?)
}

fn gif(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions, progress: Progress, stop: &AtomicBool) -> io::Result<()> {
    let ((width, height), fps) = (options.size_of(video), options.fps_of(video));
    let gpu = Gpu::new()?;
    let manager = (options.encoder != EncoderChoice::Software).then(|| gpu.manager()).transpose()?;
    let mut pictures = Pictures::open(video, manager.as_ref())?;
    let mut easel = Easel::new(&gpu, video)?;
    let (scaler, canvas) = (Scaler::new(&gpu, &easel.whole)?, Canvas::new(&gpu, width, height, DXGI_FORMAT_B8G8R8A8_UNORM)?);
    let mut file = GifWriter::new(BufWriter::new(File::create(path)?), width, height, options.gif_loop);
    let mut pixels = vec![0; width as usize * height as usize];
    let (mut next, all) = (0, cut.kept_frames()); // rang de la prochaine image du GIF
    pictures.kept(cut, |picture, at| {
        go_on(stop)?;
        let count = rules::covered(next, at.to, video.fps, fps);
        if count > 0 {
            easel.take(&gpu, picture)?;
            canvas.draw(&gpu, &scaler, |y, line| for (to, p) in pixels[y * width as usize..].iter_mut().zip(line.as_chunks::<4>().0) { *to = u32::from_le_bytes(*p); })?;
            file.add(&pixels, next * 100 / fps)?;
            next += count;
        }
        progress(at.to as f64 / all as f64);
        Ok(())
    })?;
    file.finish((all as i64 * 100 / video.fps as i64) as i32)?;
    Ok(())
}
