//! Lecture d'une vidéo avec son. Un seul fil fait tout : le fermer rend le fichier et la mémoire graphique.
use super::{reader::{Easel, Picture, Pictures}, scaler::{Canvas, Scaler}, shared::*, voice::Voice};
use crate::{cut::VideoCut, player::{self, Goal, Shared, Shown}, rules::VideoInfo};
use crow_core::log;
use std::{io, thread, time::{Duration, Instant}};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_R8G8B8A8_UNORM;

pub struct Player;
impl Player {
    /// Voir `crate::player::Player::open`.
    pub fn open(video: VideoInfo, size: (i32, i32), silent: bool, tell: impl Fn() + Send + Sync + 'static) -> player::Player { player::Player::open(run, video, size, silent, tell) }
}

fn run(video: &VideoInfo, shared: &Shared, silent: bool) -> io::Result<()> {
    let _session = Session::new()?;
    let mut screen = None;
    loop {
        let goal = shared.next()?;
        let act = |screen: &mut Screen| match &goal {
            Some(Goal::Play(cut, from)) => play(video, cut, *from, screen, shared, silent),
            Some(Goal::Show(frame)) => screen.show(*frame, shared, &mut || Ok(())),
            None => screen.again(shared),
        };
        let done = match &mut screen { Some(s) => act(s), none => Screen::open(video, true).and_then(|s| act(none.insert(s))) };
        // La carte graphique ne sait pas tout décoder, et peut disparaître en route : le processeur reprend, sur une carte rouverte.
        if let Err(e) = done { log::error("Décodage par la carte graphique", &e); screen = None; act(screen.insert(Screen::open(video, false)?))?; }
    }
}

fn play(video: &VideoInfo, cut: &VideoCut, from: i32, screen: &mut Screen, shared: &Shared, silent: bool) -> io::Result<()> {
    let listen = |rank: i32| if silent || !video.has_sound { None } else { Voice::new(video, cut, rank).inspect_err(|e| log::error("Sortie audio", e)).ok() };
    let mut start = cut.rank_of(from);
    screen.show(cut.frame_at(start).unwrap_or(from), shared, &mut || Ok(()))?; // prête avant que l'heure ne parte
    let (mut voice, mut since, mut told) = (listen(start), Instant::now(), None);
    while !shared.called() {
        let past = match voice.as_mut().map(|v| v.feed().and_then(|()| v.heard())) {
            Some(Ok(t)) => t,
            None => since.elapsed(),
            Some(Err(_)) => { // casque débranché : la sortie suivante reprend, ou la vidéo continue sans son
                start = told.map_or(start, |f| cut.rank_of(f));
                (voice, since) = (listen(start), Instant::now());
                continue;
            }
        }.as_secs_f64() * video.fps as f64;
        let Some(frame) = cut.frame_at(start + past as i32) else { shared.reach(None); return Ok(()); };
        screen.show(frame, shared, &mut || voice.as_mut().map_or(Ok(()), |v| { let _ = v.feed(); Ok(()) }))?;
        if told != Some(frame) { told = Some(frame); shared.reach(told); }
        let wait = (1.0 - past.fract()) / video.fps as f64;
        thread::sleep(Duration::from_secs_f64(wait.clamp(0.001, 0.03))); // et non la condition, précise à 15 ms près seulement
    }
    Ok(())
}

/// L'image décodée, et celle qui la suit.
struct Screen { held: Option<(Picture, i32)>, next: Option<(Picture, i32)>, pictures: Pictures, drawn: Option<i32>, canvas: Option<(Scaler, Canvas)>, easel: Easel, video: VideoInfo, gpu: Gpu }

impl Screen {
    fn open(video: &VideoInfo, hardware: bool) -> io::Result<Screen> {
        let gpu = Gpu::new()?;
        let manager = hardware.then(|| gpu.manager()).transpose()?;
        let mut pictures = Pictures::open(video, manager.as_ref())?;
        let next = pictures.read()?;
        Ok(Screen { held: None, next, pictures, drawn: None, canvas: None, easel: Easel::new(&gpu, video)?, video: video.clone(), gpu })
    }

    /// `busy` est appelé entre deux images décodées.
    fn show(&mut self, frame: i32, shared: &Shared, busy: &mut dyn FnMut() -> io::Result<()>) -> io::Result<()> {
        let frame = frame.clamp(0, self.video.frames - 1);
        let since = self.held.as_ref().map(|h| h.1);
        // Aller plus loin qu'une seconde coûte moins en repartant d'une image complète ; revenir en arrière l'exige.
        if since.is_some_and(|s| frame < s) || frame > since.unwrap_or(0) + self.video.fps && self.next.as_ref().is_some_and(|n| n.1 <= frame) {
            (self.held, self.next) = (None, None);
            self.pictures.seek(frame)?;
            self.next = self.pictures.read()?;
        }
        while self.next.as_ref().is_some_and(|n| n.1 <= frame || self.held.is_none()) {
            self.held = self.next.take();
            self.next = self.pictures.read()?;
            if shared.board().closed { return Ok(()); }
            busy()?;
        }
        let Some((_, since)) = self.held else { return Err(io::ErrorKind::UnexpectedEof.into()) };
        if self.drawn == Some(since) && !shared.board().resized { return Ok(()); }
        self.drawn = Some(since);
        self.again(shared)
    }

    /// Redessine l'image montrée, à la taille de la place offerte, jamais plus grande que la vidéo.
    fn again(&mut self, shared: &Shared) -> io::Result<()> {
        let (Some((picture, frame)), Some((w, h))) = (&self.held, shared.fit(&self.video)) else { return Ok(()) };
        self.easel.take(&self.gpu, picture)?;
        if self.canvas.as_ref().is_none_or(|c| (c.1.width, c.1.height) != (w, h)) { self.canvas = Some((Scaler::new(&self.gpu, &self.easel.whole)?, Canvas::new(&self.gpu, w, h, DXGI_FORMAT_R8G8B8A8_UNORM)?)); }
        let (scaler, canvas) = self.canvas.as_ref().expect("créée");
        let mut pixels = Vec::with_capacity(w as usize * h as usize * 4);
        canvas.draw(&self.gpu, scaler, |_, line| pixels.extend_from_slice(line))?;
        let frame = *frame;
        shared.say(|n| n.picture = Some(Shown { width: w, height: h, pixels, frame }));
        Ok(())
    }
}
