//! Vignette, taille et durée d'une vidéo, lues par GStreamer.
use crow_core::Bitmap;
use crow_media::linux::reader;
use std::{path::Path, time::Duration};

pub struct VideoPreview { pub image: Option<Bitmap>, pub size: (u32, u32), pub length: Duration }

/// Bloque. `None` si la vidéo est illisible, abîmée ou supprimée, ou si GStreamer manque : elle reste dans la liste, sans image.
pub fn read(path: &Path, side: u32) -> Option<VideoPreview> {
    let about = reader::about(path).ok()?;
    let image = reader::preview(path, side as i32).ok().map(|(w, h, pixels)| Bitmap::from_bytes(&pixels, w, h, true));
    Some(VideoPreview { image, size: (about.width as u32, about.height as u32), length: Duration::from_secs_f64(about.frames as f64 / about.fps.max(1) as f64) })
}
