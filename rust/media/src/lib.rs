//! Filmer l'écran et le son, relire, découper et exporter une vidéo. Les règles seules, sauf dans `windows` et `linux` : ce qui parle au système est reçu en paramètre.
//! Toutes les heures sont en unités de 100 ns, comme celles de Media Foundation.
#![deny(unsafe_code)]

pub mod clock;
pub mod cut;
pub mod export_form;
pub mod gif;
pub mod lost;
pub mod marks;
pub mod player;
pub mod recording;
pub mod rules;
pub mod session;
pub mod sound_track;
pub mod webcam;

pub use crow_core::video::{self as options, TICKS_PER_SECOND};

#[cfg(target_os = "linux")]
pub mod linux;
#[cfg(target_os = "linux")]
pub use linux as system;
#[cfg(windows)]
pub mod windows;
#[cfg(windows)]
pub use windows as system;
