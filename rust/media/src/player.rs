//! Montre une vidéo : l'image demandée, exacte, ou la lecture de ce que garde la découpe (REC-07). Ce qui décode est fourni par chaque système (`run`).
use crate::{cut::VideoCut, rules::VideoInfo};
use crow_core::log;
use std::{io, mem, sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError}, thread::{self, JoinHandle}};

/// Ce qui a changé depuis le dernier `take`.
#[derive(Default)]
pub struct News {
    /// La plus récente seulement.
    pub picture: Option<Shown>,
    /// Où en est la lecture.
    pub at: Option<i32>,
    pub ended: bool,
    pub failed: bool,
}
/// `pixels` : rouge, vert, bleu et opacité, sur un octet chacun.
pub struct Shown { pub width: i32, pub height: i32, pub pixels: Vec<u8>, pub frame: i32 }

#[derive(Clone)]
pub enum Goal { Show(i32), Play(VideoCut, i32) }

#[derive(Default)]
pub struct Board { pub goal: Option<Goal>, pub size: (i32, i32), pub resized: bool, pub closed: bool, news: News, told: bool }

/// Entre la fenêtre et le fil qui décode.
pub struct Shared { board: Mutex<Board>, woken: Condvar, tell: Box<dyn Fn() + Send + Sync> }

impl Shared {
    pub fn board(&self) -> MutexGuard<'_, Board> { self.board.lock().unwrap_or_else(PoisonError::into_inner) }
    pub fn say(&self, what: impl FnOnce(&mut News)) { self.change(|b| what(&mut b.news)); }
    /// Où en est la lecture ; `None` : elle est finie. Déjà remplacée par un autre ordre, elle ne dit plus rien.
    pub fn reach(&self, at: Option<i32>) { self.change(|b| if b.goal.is_none() { (b.news.at, b.news.ended) = (at, at.is_none()); }); }
    /// Une seule annonce à la fois : une fenêtre occupée ne reçoit ensuite que la dernière image.
    fn change(&self, what: impl FnOnce(&mut Board)) {
        let mut b = self.board();
        what(&mut b);
        if !mem::replace(&mut b.told, true) { drop(b); (self.tell)(); }
    }
    /// Un ordre attend : la lecture en cours s'arrête.
    pub fn called(&self) -> bool { let b = self.board(); b.closed || b.goal.is_some() }
    /// Attend le prochain ordre ; `None` : seule la place offerte a changé. Une erreur `Interrupted` : c'est fini.
    pub fn next(&self) -> io::Result<Option<Goal>> {
        let mut b = self.woken.wait_while(self.board(), |b| !b.closed && b.goal.is_none() && !b.resized).unwrap_or_else(PoisonError::into_inner);
        if b.closed { return Err(io::ErrorKind::Interrupted.into()); }
        Ok(b.goal.take())
    }
    /// Taille de l'image dans la place offerte, jamais plus grande que la vidéo ; `None` si elle ne se voit pas.
    pub fn fit(&self, video: &VideoInfo) -> Option<(i32, i32)> {
        let (w, h) = { let mut b = self.board(); b.resized = false; b.size };
        if w < 1 || h < 1 { return None; }
        let (vw, vh) = (video.width as f64, video.height as f64);
        let scale = (w as f64 / vw).min(h as f64 / vh).min(1.0);
        Some((((vw * scale).round() as i32).max(1), ((vh * scale).round() as i32).max(1)))
    }
}

/// Décode sur son fil, jusqu'à ce que `Shared::next` dise que c'est fini. Le booléen : rien n'est joué.
pub type Run = fn(&VideoInfo, &Shared, bool) -> io::Result<()>;

pub struct Player { shared: Arc<Shared>, thread: Option<JoinHandle<()>> }

impl Player {
    /// `size` : place offerte, en pixels. `silent` : rien n'est joué. `tell` est appelé d'un autre fil ; lire alors `take`.
    pub fn open(run: Run, video: VideoInfo, size: (i32, i32), silent: bool, tell: impl Fn() + Send + Sync + 'static) -> Player {
        let shared = Arc::new(Shared { board: Mutex::new(Board { goal: Some(Goal::Show(0)), size, ..Default::default() }), woken: Condvar::new(), tell: Box::new(tell) });
        let of = shared.clone();
        let thread = thread::spawn(move || match run(&video, &of, silent) {
            Err(e) if !of.board().closed => { log::error("Lecture d'une vidéo", &e); of.say(|n| n.failed = true); }
            _ => {}
        });
        Player { shared, thread: Some(thread) }
    }
    fn ask(&self, what: impl FnOnce(&mut Board)) { what(&mut self.shared.board()); self.shared.woken.notify_one(); }

    fn aim(&self, goal: Goal) { self.ask(|b| (b.goal, b.news.at, b.news.ended) = (Some(goal), None, false)); }

    /// Montre une image, et arrête la lecture. La dernière demande l'emporte.
    pub fn show(&self, frame: i32) { self.aim(Goal::Show(frame)); }
    /// Joue ce que garde la découpe, à partir de cette image.
    pub fn play(&self, cut: &VideoCut, from: i32) { self.aim(Goal::Play(cut.clone(), from)); }
    pub fn resize(&self, width: i32, height: i32) { self.ask(|b| if b.size != (width, height) { (b.size, b.resized) = ((width, height), true); }); }
    pub fn take(&self) -> News { let mut b = self.shared.board(); b.told = false; mem::take(&mut b.news) }
}
impl Drop for Player {
    fn drop(&mut self) {
        self.ask(|b| b.closed = true);
        if let Some(t) = self.thread.take() { let _ = t.join(); } // le fichier est rendu au retour : il peut être supprimé
    }
}
