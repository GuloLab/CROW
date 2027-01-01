//! Une image à chaque clic (CAP-20). Les boutons sont relevés par l'appelant, sans hook ; le clavier ne l'est jamais.
use crate::{Bitmap, PixelRect, geom::pt, shots::StepShot};
use std::{sync::mpsc, thread, time::Duration};

/// Intervalle entre deux relevés.
pub const POLL: Duration = Duration::from_millis(8);
const DOUBLE_CLICK: Duration = Duration::from_millis(500);
const NAME_LIMIT: Duration = Duration::from_millis(500);

pub struct StepRecorder {
    held: [bool; 2],
    last: Option<(Duration, (i32, i32))>,
}

impl Default for StepRecorder {
    fn default() -> Self { StepRecorder { held: [true, true], last: None } } // le clic qui a lancé l'enregistrement ne compte pas
}

impl StepRecorder {
    pub fn new() -> StepRecorder { Self::default() }

    /// Un relevé. `at` : le pointeur, à lire avant les boutons. `buttons` : gauche puis droit, (enfoncé, enfoncé depuis le relevé précédent).
    /// `swapped` : boutons inversés dans Windows. `aim` : ce qui est montré pour un clic à cet endroit, `None` pour un clic à ne pas retenir.
    /// `name` : nom de l'élément à cet endroit, demandé sur son propre fil. `shoot` : image de la zone.
    #[allow(clippy::too_many_arguments)]
    pub fn look(
        &mut self, now: Duration, at: (i32, i32), buttons: [(bool, bool); 2], swapped: bool,
        aim: impl Fn((i32, i32)) -> Option<PixelRect>,
        name: impl FnOnce((i32, i32)) -> Option<String> + Send + 'static,
        shoot: impl FnOnce(PixelRect) -> Bitmap,
    ) -> Option<StepShot> {
        let mut found = None;
        for (i, (down, pressed)) in buttons.into_iter().enumerate() {
            let click = (down || pressed) && !self.held[i];
            self.held[i] = down;
            if !click { continue; }
            // Un double-clic est une seule étape.
            let again = self.last.is_some_and(|(time, last)| now.saturating_sub(time) < DOUBLE_CLICK && (at.0 - last.0).abs() + (at.1 - last.1).abs() < 8);
            self.last = Some((now, at));
            if again { continue; }
            if let Some(zone) = aim(at).filter(|z| !z.is_empty()) { found = Some((zone, (i == 1) != swapped)); } // au plus un par relevé : le second serait un double-clic
        }
        let (zone, right) = found?;
        // Avant que le clic n'ait fermé le menu.
        let (send, named) = mpsc::channel();
        thread::spawn(move || { let _ = send.send(name(at)); });
        let image = shoot(zone);
        Some(StepShot { image, at: pt((at.0 - zone.x) as f64, (at.1 - zone.y) as f64), target: named.recv_timeout(NAME_LIMIT).ok().flatten(), right })
    }
}
