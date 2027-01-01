//! Découpe en cours : repère de lecture, sélection, passages retirés, annulation. Se manie comme du texte.
use crate::cut::{FrameRange, VideoCut, frames};

pub struct VideoSession {
    cut: VideoCut,
    position: i32,
    selection: Option<FrameRange>,
    undo: Vec<VideoCut>,
    redo: Vec<VideoCut>,
    grabbed: Option<VideoCut>,
    anchor: Option<i32>,
}

impl VideoSession {
    pub fn new(count: i32) -> VideoSession { VideoSession { cut: VideoCut::new(count), position: 0, selection: None, undo: vec![], redo: vec![], grabbed: None, anchor: None } }
    pub fn frames(&self) -> i32 { self.cut.frames() }
    pub fn cut(&self) -> &VideoCut { &self.cut }
    /// Entre deux images : de 0 à `frames()` inclus.
    pub fn position(&self) -> i32 { self.position }
    pub fn selection(&self) -> Option<FrameRange> { self.selection }

    /// `extend` : sélectionner depuis la place d'avant.
    pub fn move_to(&mut self, frame: i32, extend: bool) {
        let frame = frame.clamp(0, self.frames());
        if extend {
            let from = *self.anchor.get_or_insert(self.position);
            self.selection = (from != frame).then(|| frames(from.min(frame), from.max(frame)));
        } else {
            (self.anchor, self.selection) = (None, None);
        }
        self.position = frame;
    }

    /// La lecture avance ; la sélection reste.
    pub fn follow(&mut self, frame: i32) { (self.position, self.anchor) = (frame.clamp(0, self.frames()), None); }

    pub fn can_remove(&self) -> bool { self.selection.is_some_and(|s| self.cut.remove(s).kept_frames() < self.cut.kept_frames()) }

    pub fn remove(&mut self) {
        let Some(s) = self.selection.filter(|_| self.can_remove()) else { return };
        self.apply(self.cut.remove(s));
        self.move_to(s.from, false);
    }

    /// Ce qui peut revenir : la partie retirée de la sélection ou, sans sélection, le passage sous le repère.
    pub fn restorable(&self) -> Option<FrameRange> {
        match self.selection {
            Some(s) => self.cut.removed().iter().any(|r| r.from < s.to && r.to > s.from).then_some(s),
            None => self.cut.removed().iter().find(|r| r.contains(self.position.min(self.frames() - 1))).copied(),
        }
    }

    pub fn restore(&mut self) {
        if let Some(r) = self.restorable() { self.apply(self.cut.restore(r)); }
    }

    /// Début ou fin saisi à la souris : tout le geste s'annule d'un coup.
    pub fn grab(&mut self) {
        self.grabbed = Some(self.cut.clone());
        self.move_to(self.position, false);
    }

    pub fn trim(&mut self, start: bool, frame: i32) {
        self.cut = if start { self.cut.move_start(frame) } else { self.cut.move_end(frame) };
        self.position = if start { self.cut.span().from } else { self.cut.span().to };
    }

    pub fn release(&mut self) {
        let Some(before) = self.grabbed.take() else { return };
        let now = std::mem::replace(&mut self.cut, before);
        self.apply(now);
    }

    pub fn can_undo(&self) -> bool { !self.undo.is_empty() }
    pub fn can_redo(&self) -> bool { !self.redo.is_empty() }

    pub fn undo(&mut self) {
        let Some(cut) = self.undo.pop() else { return };
        self.redo.push(std::mem::replace(&mut self.cut, cut));
        (self.anchor, self.selection) = (None, None);
    }

    pub fn redo(&mut self) {
        let Some(cut) = self.redo.pop() else { return };
        self.undo.push(std::mem::replace(&mut self.cut, cut));
        (self.anchor, self.selection) = (None, None);
    }

    fn apply(&mut self, cut: VideoCut) {
        if cut.kept() == self.cut.kept() { return; }
        self.undo.push(std::mem::replace(&mut self.cut, cut));
        self.redo.clear();
    }
}
