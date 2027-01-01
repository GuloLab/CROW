//! Lecture d'une vidéo avec son. Un seul fil parle à GStreamer.
use super::gst::{BOTH, Chain, Sample, damaged};
use crate::{cut::VideoCut, player::{self, Goal, Shared, Shown}, rules::VideoInfo};
use crow_core::log;
use std::{io, thread, time::Duration};

pub struct Player;
impl Player {
    pub fn open(video: VideoInfo, size: (i32, i32), silent: bool, tell: impl Fn() + Send + Sync + 'static) -> player::Player { player::Player::open(run, video, size, silent, tell) }
}

fn run(video: &VideoInfo, shared: &Shared, silent: bool) -> io::Result<()> {
    let open = |sound| Screen::open(video, shared, sound, silent);
    let quiet = |e: io::Error| { log::error("Lecture sans le son", &e); open(false) };
    let mut screen = open(video.has_sound).or_else(|e| if video.has_sound { quiet(e) } else { Err(e) })?; // aucun haut-parleur
    loop {
        let goal = match shared.next() { Err(e) if e.kind() == io::ErrorKind::Interrupted => return Ok(()), goal => goal? };
        if let Err(e) = screen.follow(&goal) {
            if !screen.sound { return Err(e); }
            let at = screen.at;
            screen = quiet(e)?; // casque débranché : la lecture reprend où elle en était
            screen.follow(&match goal { Some(Goal::Play(cut, from)) => Some(Goal::Play(cut, at.max(from))), other => other })?;
        }
    }
}

struct Screen<'a> { chain: Chain, video: &'a VideoInfo, shared: &'a Shared, sound: bool, at: i32, size: Option<(i32, i32)> }

impl<'a> Screen<'a> {
    fn open(video: &'a VideoInfo, shared: &'a Shared, sound: bool, silent: bool) -> io::Result<Self> {
        let chain = Chain::new(&format!(
            "filesrc name=file ! qtdemux name=d {BOTH} d.video_0 ! both.sink_0 both.src_0 ! decodebin ! videoconvert ! videoscale ! capsfilter name=size caps=video/x-raw,format=RGBA ! appsink name=out max-buffers=2 drop=true {}",
            if !sound { String::new() } else { format!("d.audio_0 ! both.sink_1 both.src_1 ! decodebin ! audioconvert ! audioresample ! {}", if silent { "fakesink sync=true" } else { "pulsesink client-name=CROW" }) }
        ))?.file("file", &video.path)?;
        let mut screen = Screen { chain, video, shared, sound, at: 0, size: None };
        screen.fit()?;
        screen.chain.pause()?;
        if !screen.chain.ready(5000) { screen.chain.check()?; return Err(damaged("Vidéo illisible.")); }
        Ok(screen)
    }

    /// Suit la place offerte ; faux si l'image ne se voit pas.
    fn fit(&mut self) -> io::Result<bool> {
        let size = self.shared.fit(self.video);
        if let Some((w, h)) = size && size != self.size { self.chain.put("size", c"caps", &format!("video/x-raw,format=RGBA,width={w},height={h},pixel-aspect-ratio=1/1"))?; }
        self.size = size;
        Ok(size.is_some())
    }

    fn follow(&mut self, goal: &Option<Goal>) -> io::Result<()> {
        match goal {
            Some(Goal::Play(cut, from)) => self.play(cut, *from),
            Some(Goal::Show(frame)) => self.show(*frame),
            None => self.show(self.at),
        }
    }

    /// Un instant de cette image, en nanosecondes, compté en dixièmes de sa durée : son début, arrondi, montrerait parfois la précédente.
    fn inside(&self, frame: i32, tenths: i64) -> i64 { (self.video.time_of(frame) * 10 + self.video.time_of(1) * tenths) * 10 }

    fn show(&mut self, frame: i32) -> io::Result<()> {
        self.at = frame.clamp(0, self.video.frames - 1);
        self.chain.pause()?;
        if !self.fit()? { return Ok(()); }
        self.chain.seek(self.inside(self.at, 5), None);
        match self.chain.pull_still("out", 2000) {
            Some(s) => self.say(&s, false),
            None => { self.chain.check()?; Err(damaged("Image introuvable.")) }
        }
    }

    fn play(&mut self, cut: &VideoCut, from: i32) -> io::Result<()> {
        for range in cut.kept() {
            if range.to <= from { continue; }
            // Le passage seul : ni image, ni son de ce qui est retiré.
            let end = (range.to < self.video.frames).then(|| self.inside(range.to, -1));
            self.chain.seek(self.inside(from.max(range.from), 1), end);
            self.chain.play()?;
            let mut over = false;
            loop {
                if self.shared.called() { return self.chain.pause(); }
                self.fit()?;
                if let Some(s) = self.chain.pull("out", 10) { self.say(&s, true)?; continue; }
                over |= self.chain.ended(Some(0))?; // le son aussi
                if self.chain.is_done("out") { if over { break; } thread::sleep(Duration::from_millis(2)); }
            }
        }
        self.chain.pause()?;
        self.shared.reach(None);
        Ok(())
    }

    fn say(&mut self, sample: &Sample, playing: bool) -> io::Result<()> {
        let ((width, height), frame) = (sample.size(), (sample.time() as f64 * self.video.fps as f64 / 1e9 + 0.1) as i32);
        self.at = frame.clamp(0, self.video.frames - 1);
        let mut pixels = vec![0; width as usize * height as usize * 4];
        sample.copy_to(&mut pixels)?;
        let frame = self.at;
        self.shared.say(|n| n.picture = Some(Shown { width, height, pixels, frame }));
        if playing { self.shared.reach(Some(frame)); }
        Ok(())
    }
}
