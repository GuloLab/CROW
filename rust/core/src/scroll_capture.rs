//! Fait défiler une page et l'assemble (CAP-12). Si l'utilisateur l'a choisi, dès qu'il reprend la souris, ou si rien ne bouge, c'est lui qui fait défiler.
//! L'écran et la molette sont fournis par l'appelant.
use crate::{Bitmap, stitcher::{Frame, Stitcher}};
use std::{sync::{Arc, atomic::{AtomicBool, AtomicUsize, Ordering::Relaxed}}, thread, time::Duration};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ScrollEnd {
    /// Bas de la page atteint.
    Bottom,
    /// Arrêté par l'utilisateur.
    Stopped,
    /// Suite introuvable : seule la partie assemblée est rendue.
    Lost,
    /// Image la plus haute que CROW sait garder.
    Full,
}

const SEARCH: u32 = 21; // essais pour retrouver la suite, chacun d'un tiers de zone environ

/// Partagé avec l'interface pendant que [`ScrollCapture::run`] bloque un autre fil.
#[derive(Default)]
pub struct ScrollState { stopping: AtomicBool, manual: AtomicBool, astray: AtomicBool, height: AtomicUsize }

impl ScrollState {
    pub fn stop(&self) { self.stopping.store(true, Relaxed); }
    /// CROW fait défiler ; sinon, c'est à l'utilisateur.
    pub fn auto(&self) -> bool { !self.manual.load(Relaxed) }
    /// À choisir avant le départ.
    pub fn set_auto(&self, auto: bool) { self.manual.store(!auto, Relaxed); }
    /// Défilement à la main : l'image actuelle ne se raccorde pas, il faut revenir un peu en arrière.
    pub fn astray(&self) -> bool { self.astray.load(Relaxed) }
    /// Hauteur assemblée jusqu'ici.
    pub fn height(&self) -> usize { self.height.load(Relaxed) }
}

/// `see` : image de la zone à cet instant. `wheel` : tourne la molette de ce nombre de crans vers le bas, ou vers le haut ; faux si l'utilisateur a repris la souris.
pub struct ScrollCapture<S, W> {
    stitcher: Stitcher,
    view: usize,
    state: Arc<ScrollState>,
    see: S,
    wheel: W,
    /// Temps laissé à la page pour réagir à la molette. Raccourci par les essais.
    pub pause: Duration,
}

impl<E, S: FnMut() -> Result<Bitmap, E>, W: FnMut(i32) -> bool> ScrollCapture<S, W> {
    pub fn new(first: &Bitmap, see: S, wheel: W) -> Self {
        let stitcher = Stitcher::new(Frame::new(first));
        let state = Arc::new(ScrollState::default());
        state.height.store(stitcher.height(), Relaxed);
        ScrollCapture { view: stitcher.height(), stitcher, state, see, wheel, pause: Duration::from_millis(120) }
    }

    pub fn state(&self) -> Arc<ScrollState> { self.state.clone() }

    /// Bloque jusqu'à la fin : à lancer hors du fil d'interface.
    pub fn run(mut self) -> Result<(Bitmap, ScrollEnd), E> {
        let end = self.scroll()?;
        Ok((self.stitcher.result(), end))
    }

    fn look(&mut self) -> Result<Frame, E> { Ok(Frame::new(&(self.see)()?)) }

    fn add(&mut self, frame: Frame) -> Option<i32> {
        let added = self.stitcher.add(frame);
        self.state.height.store(self.stitcher.height(), Relaxed);
        added
    }

    fn scroll(&mut self) -> Result<ScrollEnd, E> {
        let (mut notches, mut still, mut lost) = (1, 0, 0);
        let mut back = false; // on remonte vers ce qui est déjà pris
        while !self.state.stopping.load(Relaxed) {
            if self.stitcher.is_full() { return Ok(ScrollEnd::Full); }
            if !self.state.auto() {
                let frame = self.look()?;
                let astray = self.add(frame).is_none();
                self.state.astray.store(astray, Relaxed);
                thread::sleep(self.pause / 4);
                continue;
            }
            if still == 0 && !(self.wheel)(if back { -notches } else { notches }) { self.state.set_auto(false); continue; }
            let frame = self.settled()?;
            match self.add(frame) {
                // Trop loin d'un coup, parfois parce que l'utilisateur tourne aussi la molette.
                None => {
                    lost += 1;
                    if lost > SEARCH { return Ok(ScrollEnd::Lost); }
                    (back, still) = (true, 0);
                }
                // Remontée au-dessus de ce qui est pris : il suffit de redescendre.
                Some(..0) => {
                    lost += 1;
                    if lost > SEARCH { return Ok(ScrollEnd::Lost); }
                    (back, still) = (false, 0);
                }
                // Revenu sans avoir croisé la suite, comme après un grand blanc : cran par cran, trois fois au plus.
                Some(0) if back => {
                    lost += SEARCH / 3;
                    if lost > SEARCH { return Ok(ScrollEnd::Lost); }
                    (back, notches) = (false, 1);
                }
                Some(0) => {
                    still += 1;
                    if still < 3 { continue; } // page lente à répondre
                    if self.stitcher.height() > self.view { return Ok(ScrollEnd::Bottom); }
                    self.state.set_auto(false); // rien n'a bougé : fenêtre d'administrateur, ou qui ignore la molette
                }
                Some(rows) => {
                    // Un bon recouvrement reste visible, dans ce qui défile.
                    if !back { notches = ((self.view.min(self.stitcher.moving()) as f64 * 0.35 * notches as f64 / rows as f64) as i32).clamp(1, 10); }
                    (still, lost, back) = (0, 0, false);
                }
            }
        }
        Ok(ScrollEnd::Stopped)
    }

    /// Attend la fin de l'animation : deux images de suite identiques. Une page toujours animée est prise telle quelle.
    fn settled(&mut self) -> Result<Frame, E> {
        thread::sleep(self.pause);
        let mut last = self.look()?;
        for _ in 0..8 {
            if self.state.stopping.load(Relaxed) { break; }
            thread::sleep(self.pause / 3);
            let next = self.look()?;
            if next.same_as(&last) { break; }
            last = next;
        }
        Ok(last)
    }
}
