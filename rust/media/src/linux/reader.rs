//! Relit une vidéo : ce qu'elle contient, ses images décodées et son son.
use super::{file::times, gst::{Chain, Sample, damaged}};
use crate::{cut::{FrameRange, VideoCut}, rules::{self, VideoInfo}, sound_track::RATE};
use std::{io, path::Path, rc::Rc};

/// Ce que contient une vidéo, sans la décoder. Erreur si elle est illisible, ou sans image.
pub fn about(path: &Path) -> io::Result<VideoInfo> {
    let none = || damaged("Vidéo sans image.");
    let video = times(path, "video_0")?;
    if video.is_empty() { return Err(none()); }
    let first = Chain::new("filesrc name=file ! qtdemux name=d d.video_0 ! appsink name=out sync=false max-buffers=1")?.file("file", path)?.playing()?.next("out")?.ok_or_else(none)?;
    let (width, height) = first.size();
    if width < 2 || height < 2 { return Err(none()); }
    // L'écart le plus courant entre deux images : une image perdue l'allonge, sans changer la cadence.
    let mut starts: Vec<_> = video.iter().map(|t| t.0).collect();
    starts.sort_unstable();
    let mut steps: Vec<_> = starts.windows(2).map(|w| w[1] - w[0]).filter(|d| *d > 0).collect();
    steps.sort_unstable();
    let fps = steps.get(steps.len() / 2).map_or(30, |s| (1e9 / *s as f64).round_ties_even().clamp(1.0, 240.0) as i32);
    let end = video.iter().map(|t| t.0 + t.1).max().unwrap_or(0);
    let frames = ((end as f64 * fps as f64 / 1e9).round_ties_even() as i32).max(1);
    Ok(VideoInfo { path: path.into(), width, height, fps, frames, has_sound: !times(path, "audio_0")?.is_empty() })
}

/// Une image de la vidéo, réduite pour tenir dans un carré de ce côté : largeur, hauteur, et pixels BGRA opaques.
pub fn preview(path: &Path, side: i32) -> io::Result<(i32, i32, Vec<u8>)> {
    let chain = Chain::new(&format!("filesrc name=file ! qtdemux name=d d.video_0 ! queue ! decodebin ! videoconvert ! videoscale method=lanczos ! video/x-raw,format=BGRx,width=[2,{side}],height=[2,{side}],pixel-aspect-ratio=1/1 ! appsink name=out sync=false max-buffers=1"))?.file("file", path)?;
    chain.pause()?;
    let Some(sample) = chain.pull_still("out", 5000) else { chain.check()?; return Err(damaged("Vidéo illisible.")) };
    let (w, h) = sample.size();
    let mut pixels = vec![0; w as usize * h as usize * 4];
    sample.copy_to(&mut pixels)?;
    for p in pixels.as_chunks_mut::<4>().0 { p[3] = 255; }
    Ok((w, h, pixels))
}

/// Images de l'original, décodées, dans ce format et à cette taille.
pub struct Pictures { chain: Chain, video: VideoInfo }

impl Pictures {
    pub fn open(video: &VideoInfo, format: &str, width: i32, height: i32) -> io::Result<Pictures> {
        let chain = Chain::new(&format!("filesrc name=file ! qtdemux name=d d.video_0 ! queue ! decodebin ! videoconvert ! videoscale method=lanczos add-borders=false ! video/x-raw,format={format},width={width},height={height},pixel-aspect-ratio=1/1{} ! appsink name=out sync=false max-buffers=4",
            if format == "I420" { ",colorimetry=bt709" } else { "" }))?.file("file", &video.path)?.playing()?.prepared()?;
        Ok(Pictures { chain, video: video.clone() })
    }

    /// Images gardées, et les rangs qu'elles couvrent dans la vidéo découpée.
    pub fn kept(&mut self, cut: &VideoCut, mut each: impl FnMut(&Sample, FrameRange) -> io::Result<()>) -> io::Result<()> {
        let mut before = 0; // images gardées avant ce passage
        for range in cut.kept() {
            self.chain.seek(self.video.time_of(range.from) * 100, None);
            let mut held: Option<(Sample, i32)> = None;
            // Une image dure jusqu'à la suivante : on ne l'écrit donc qu'en la connaissant.
            loop {
                let next = self.chain.next("out")?;
                let rank = next.as_ref().map_or(range.to, |s| (s.time() as f64 * self.video.fps as f64 / 1e9).round_ties_even() as i32);
                if let Some((picture, since)) = &held && let Some(at) = rules::ranks(before, range, *since, rank) { each(picture, at)?; }
                let Some(next) = next.filter(|_| rank < range.to) else { break };
                held = Some((next, rank));
            }
            before += range.count();
        }
        Ok(())
    }
}

type Blocks = Box<dyn Iterator<Item = io::Result<(i64, Vec<f32>)>>>;

/// Son gardé, bout à bout, en morceaux de gauche et droite alternées, 48 kHz. Il finit avec l'image.
pub fn sound(video: &VideoInfo, cut: &VideoCut) -> io::Result<impl Iterator<Item = io::Result<Vec<f32>>> + use<>> {
    let chain = Chain::new(&format!("filesrc name=file ! qtdemux name=d d.audio_0 ! queue ! decodebin ! audioconvert ! audioresample ! audio/x-raw,format=F32LE,layout=interleaved,rate={RATE},channels=2 ! appsink name=out sync=false max-buffers=20"))?;
    let chain = Rc::new(chain.file("file", &video.path)?.playing()?.prepared()?);
    Ok(rules::kept_sound(video, cut, move |from| -> Blocks {
        chain.seek(from * 1_000_000_000 / RATE as i64, None);
        let chain = chain.clone();
        Box::new(std::iter::from_fn(move || {
            let sample = match chain.next("out") { Ok(s) => s?, Err(e) => return Some(Err(e)) };
            Some(sample.floats().map(|f| ((sample.time() as f64 * RATE as f64 / 1e9).round_ties_even() as i64, f)))
        }))
    }))
}
