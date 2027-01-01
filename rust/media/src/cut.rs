//! Ce qui est retiré d'une vidéo (REC-08). Le début et la fin sont des passages comme les autres.

/// Suite d'images, la dernière exclue.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct FrameRange { pub from: i32, pub to: i32 }

pub const fn frames(from: i32, to: i32) -> FrameRange { FrameRange { from, to } }

impl FrameRange {
    pub fn count(&self) -> i32 { self.to - self.from }
    pub fn contains(&self, frame: i32) -> bool { frame >= self.from && frame < self.to }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct VideoCut {
    /// Nombre d'images de l'original.
    frames: i32,
    /// Dans l'ordre, sans se toucher.
    removed: Vec<FrameRange>,
}

impl VideoCut {
    pub fn new(frames: i32) -> VideoCut { VideoCut { frames, removed: vec![] } }
    pub fn frames(&self) -> i32 { self.frames }
    pub fn removed(&self) -> &[FrameRange] { &self.removed }

    pub fn kept(&self) -> Vec<FrameRange> {
        let mut all = vec![];
        let mut from = 0;
        for r in &self.removed {
            if r.from > from { all.push(frames(from, r.from)); }
            from = r.to;
        }
        if from < self.frames { all.push(frames(from, self.frames)); }
        all
    }

    pub fn kept_frames(&self) -> i32 { self.frames - self.removed.iter().map(FrameRange::count).sum::<i32>() }

    /// Première et dernière image gardées ; le début et la fin de l'original si tout est retiré.
    pub fn span(&self) -> FrameRange {
        let kept = self.kept();
        match (kept.first(), kept.last()) { (Some(a), Some(b)) => frames(a.from, b.to), _ => frames(0, self.frames) }
    }

    /// Retire un passage. Inchangé s'il ne resterait plus rien.
    pub fn remove(&self, range: FrameRange) -> VideoCut {
        let mut whole = frames(range.from.max(0), range.to.min(self.frames));
        if whole.count() <= 0 { return self.clone(); }
        let mut removed = vec![];
        for r in &self.removed {
            if r.from <= range.to.min(self.frames) && r.to >= range.from.max(0) { whole = frames(whole.from.min(r.from), whole.to.max(r.to)); } else { removed.push(*r); }
        }
        removed.push(whole);
        removed.sort_by_key(|r| r.from);
        let cut = VideoCut { frames: self.frames, removed };
        if cut.kept_frames() > 0 { cut } else { self.clone() }
    }

    /// Remet un passage, ou la partie d'un passage, qui avait été retiré.
    pub fn restore(&self, range: FrameRange) -> VideoCut {
        let mut removed: Vec<_> = self.removed.iter().flat_map(|r| [frames(r.from, r.to.min(range.from)), frames(r.from.max(range.to), r.to)]).filter(|r| r.count() > 0).collect();
        removed.dedup(); // les deux moitiés d'un passage que `range` ne touche pas
        VideoCut { frames: self.frames, removed }
    }

    /// Déplace le début de la vidéo, les passages retirés au milieu restant en place.
    pub fn move_start(&self, frame: i32) -> VideoCut {
        let to = frame.clamp(0, self.span().to - 1);
        self.restore(frames(0, self.span().from)).remove(frames(0, to))
    }

    pub fn move_end(&self, frame: i32) -> VideoCut {
        let from = frame.clamp(self.span().from + 1, self.frames);
        self.restore(frames(self.span().to, self.frames)).remove(frames(from, self.frames))
    }

    /// Première image gardée à partir de celle-ci.
    pub fn next_kept(&self, frame: i32) -> Option<i32> { self.kept().iter().find(|r| r.to > frame).map(|r| frame.max(r.from)) }

    /// Image qui a ce rang dans la vidéo découpée ; aucune après la dernière.
    pub fn frame_at(&self, rank: i32) -> Option<i32> {
        let mut left = rank.max(0);
        for r in self.kept() { if left < r.count() { return Some(r.from + left); } left -= r.count(); }
        None
    }

    /// Rang d'une image dans la vidéo découpée.
    pub fn rank_of(&self, frame: i32) -> i32 { self.kept().iter().map(|r| (frame - r.from).clamp(0, r.count())).sum() }
}
