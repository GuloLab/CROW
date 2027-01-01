//! Ce qu'une capture donne à lire et à montrer.
use crate::{Bitmap, Point, Rect};

#[derive(Clone, Debug, PartialEq)]
pub struct TextWord {
    pub text: String,
    /// En pixels de l'image.
    pub place: Rect,
}

#[derive(Clone, Debug)]
pub struct StepShot {
    pub image: Bitmap,
    /// Le clic, en pixels de l'image.
    pub at: Point,
    /// Nom du bouton, du menu ou du champ cliqué ; `None` s'il n'en donne pas.
    pub target: Option<String>,
    /// Bouton droit.
    pub right: bool,
}
