//! Webcam, par Video4Linux : la lumière de l'appareil s'éteint dès qu'elle est fermée.
use super::gst::Chain;
use crate::webcam::Webcam;
use crow_core::log;
use std::{fs, io, path::Path, sync::Arc};

/// Identifiant et nom. N'en allume aucune.
pub fn all() -> Vec<(String, String)> {
    let read = |device: &Path, what: &str| fs::read_to_string(device.join(what)).unwrap_or_default().trim().to_owned();
    let mut all: Vec<_> = fs::read_dir("/sys/class/video4linux").into_iter().flatten().flatten().map(|d| d.path())
        .filter(|d| read(d, "index") == "0") // les autres index ne donnent pas d'image
        .filter_map(|d| Some((format!("/dev/{}", d.file_name()?.to_str()?), read(&d, "name")))).collect();
    all.sort();
    all
}

/// Allume cette webcam, ou la première si elle manque. Perdue, elle est redemandée. `test` : une mire, rien n'est allumé.
pub fn open(id: Option<String>, test: bool) -> Arc<Webcam> {
    let mut told = false;
    Webcam::open(move |camera| {
        let done = film(camera, id.as_deref(), test);
        if let Err(e) = &done && !camera.is_closed() && !std::mem::replace(&mut told, true) { log::error("Webcam", e); } // une fois, pas à chaque essai
        done
    })
}

/// Jusqu'à la fermeture. En échec si l'appareil manque ou ne répond plus.
fn film(camera: &Webcam, id: Option<&str>, test: bool) -> io::Result<()> {
    let chain = if test {
        Chain::new("videotestsrc pattern=solid-color foreground-color=0xff00c000 is-live=true ! video/x-raw,format=BGRx,width=320,height=240,framerate=30/1 ! appsink name=out sync=false max-buffers=1 drop=true")?
    } else {
        let all = all();
        let Some((device, _)) = all.iter().find(|d| Some(&*d.0) == id).or(all.first()) else { return Err(io::Error::new(io::ErrorKind::NotFound, "Aucune webcam.")) };
        Chain::new("v4l2src name=camera ! video/x-raw,width=[320,1280],framerate=[15/1,60/1];image/jpeg,width=[320,1280],framerate=[15/1,60/1] ! decodebin ! videoconvert ! video/x-raw,format=BGRx ! appsink name=out sync=false max-buffers=1 drop=true")?.set("camera", c"device", device)?
    }.playing()?;
    while !camera.is_closed() {
        if let Some(sample) = chain.pull("out", 100) {
            let (w, h) = sample.size();
            camera.put(w, h, |to| { let _ = sample.copy_to(to); });
            continue;
        }
        chain.check()?;
        if camera.is_frozen() { return Err(io::ErrorKind::TimedOut.into()); }
    }
    Ok(())
}
