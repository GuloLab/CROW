//! Vignette, taille et durée d'une vidéo, lues et gardées par Windows comme pour l'Explorateur.
use crow_core::{Bitmap, picture_import};
use std::{path::Path, time::Duration};
use windows::{Storage::{FileProperties::{ThumbnailMode, ThumbnailType}, StorageFile, Streams::DataReader}, core::{HSTRING, Result}};

pub struct VideoPreview { /** Aucune si Windows n'en a pas. */ pub image: Option<Bitmap>, pub size: (u32, u32), pub length: Duration }

/// Bloque. `None` si la vidéo est illisible, abîmée ou supprimée : elle reste dans la liste, sans image.
pub fn read(path: &Path, side: u32) -> Option<VideoPreview> {
    (|| -> Result<VideoPreview> {
        let file = StorageFile::GetFileFromPathAsync(&HSTRING::from(path.as_os_str()))?.join()?;
        let about = file.Properties()?.GetVideoPropertiesAsync()?.join()?;
        let image = (|| -> Result<Option<Bitmap>> {
            let thumbnail = file.GetThumbnailAsyncOverloadDefaultOptions(ThumbnailMode::SingleItem, side)?.join()?; // les autres modes rognent l'image
            if thumbnail.Type()? != ThumbnailType::Image { return Ok(None); } // l'icône du lecteur
            let size = thumbnail.Size()? as u32;
            let reader = DataReader::CreateDataReader(&thumbnail)?;
            reader.LoadAsync(size)?.join()?;
            let mut bytes = vec![0; size as usize];
            reader.ReadBytes(&mut bytes)?;
            Ok(picture_import::read(&bytes, side as i32).ok())
        })().ok().flatten();
        Ok(VideoPreview { image, size: (about.Width()?, about.Height()?), length: Duration::from_nanos(about.Duration()?.duration.max(0) as u64 * 100) })
    })().ok()
}
