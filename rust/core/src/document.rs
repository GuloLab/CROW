use crate::{Annotation, Bitmap, Color, Guid, Kind, Moment, PixelRect, annotation::is_default, geom::round};
use serde::{Deserialize, Serialize};
use std::sync::Arc;

/// Image d'origine, jamais modifiée ni contenue ici. L'empreinte la retrouve dans le projet.
#[derive(Clone, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct ImageRef {
    pub sha256: String,
    /// Une fois l'image tournée, comme toutes les coordonnées du document.
    pub width: i32,
    pub height: i32,
    /// Quarts de tour vers la droite, de 0 à 3, après le retournement.
    #[serde(default, skip_serializing_if = "is_default")]
    pub turns: i32,
    /// Gauche et droite échangées.
    #[serde(default, skip_serializing_if = "is_default")]
    pub mirrored: bool,
    /// Bandes retirées, dans l'ordre, une fois l'image tournée. Elles restent dans le fichier d'origine.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub cuts: Option<Vec<Cut>>,
}

impl ImageRef {
    pub fn new(width: i32, height: i32) -> ImageRef { ImageRef { width, height, ..Default::default() } }
    /// Taille avant le retrait des bandes.
    pub fn uncut(&self) -> (i32, i32) {
        let gone = |rows| self.cuts.iter().flatten().filter(|c| c.rows == rows).map(|c| c.size).sum::<i32>();
        (self.width + gone(false), self.height + gone(true))
    }
}

/// Bande retirée de l'image, d'un bord à l'autre.
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Cut {
    /// Des lignes ; sinon des colonnes.
    pub rows: bool,
    /// Première retirée, au moment du retrait.
    pub at: i32,
    pub size: i32,
}

/// Ce qui est ajouté à l'image en sortant de CROW.
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Finish {
    /// Épaisseur du cadre, en pixels de l'image ; 0 : aucun.
    pub border: i32,
    pub color: Color,
    pub shadow: bool,
    /// Taille de sortie, cadre et ombre compris ; 1 : un pixel pour un pixel.
    #[serde(serialize_with = "crate::json::number")]
    pub scale: f64,
}

impl Finish {
    pub const NONE: Finish = Finish { border: 0, color: Color::rgb(0x15, 0x18, 0x1E), shadow: false, scale: 1.0 };
    pub const MAX_BORDER: i32 = 200;
    pub const MIN_SCALE: f64 = 0.05;
    pub const MAX_SCALE: f64 = 4.0;
    const SHADOW_REACH: i32 = 24;
    /// Place prise autour du cadre visible, de chaque côté, en pixels de l'image.
    pub fn margin(&self) -> i32 { self.border + if self.shadow { Self::SHADOW_REACH } else { 0 } }
}

/// Étape d'un guide (CAP-20). Un guide n'a pas de fichier : ce sont les captures qui portent le même identifiant.
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct GuideStep {
    pub id: Guid,
    /// Celui du guide.
    pub title: String,
    pub number: i32,
    /// Ce qu'il faut faire à cette étape.
    pub text: String,
}

impl GuideStep {
    pub const MAX_TITLE: usize = 200;
    pub const MAX_TEXT: usize = 4000;
    pub const MAX_STEPS: i32 = 200;
}

/// De l'image d'origine, et de toutes les images ajoutées réunies.
pub const MAX_PIXELS: i64 = 200_000_000;
pub const MAX_SIDE: i32 = 32768;

/// Capture et ses annotations. Une copie ne coûte que des pointeurs : chaque modification donne un nouveau document, qui partage le reste avec l'ancien.
#[derive(Clone, Debug, PartialEq)]
pub struct Document {
    pub source: ImageRef,
    /// Cadre visible, en pixels de l'image d'origine.
    pub crop: PixelRect,
    /// De la plus basse à la plus haute. Les étapes sont numérotées dans cet ordre.
    pub items: Vec<Arc<Annotation>>,
    pub captured: Moment,
    pub finish: Option<Finish>,
    /// Étiquettes données par l'utilisateur. Jamais une liste vide.
    pub tags: Option<Vec<String>>,
    /// Place de cette capture dans un guide, si elle en est une étape.
    pub guide: Option<GuideStep>,
}

/// Longueur comptée comme le C#, en unités UTF-16 : les limites du format en dépendent.
pub fn utf16_len(s: &str) -> usize { s.encode_utf16().count() }
/// Le début de ce texte, dans cette limite.
pub fn utf16_cut(s: &str, most: usize) -> &str { let mut units = 0; s.char_indices().find(|(_, c)| { units += c.len_utf16(); units > most }).map_or(s, |(end, _)| &s[..end]) }

impl Document {
    pub const CURRENT_VERSION: i32 = 7;
    pub const MAX_TAGS: usize = 30;
    pub const MAX_TAG: usize = 40;

    /// Document pour une image de cette taille, sans date.
    pub fn sized(width: i32, height: i32, items: Vec<Annotation>) -> Document {
        Document { source: ImageRef::new(width, height), crop: PixelRect::new(0, 0, width, height), items: items.into_iter().map(Arc::new).collect(), captured: Moment::default(), finish: None, tags: None, guide: None }
    }
    /// Document pour cette image, sans annotation autre que le pointeur.
    pub fn of(image: &Bitmap, captured: Moment, pointer: Option<Annotation>) -> Document {
        Document { captured, ..Self::sized(image.width(), image.height(), pointer.into_iter().collect()) }
    }

    /// La plus ancienne version de CROW qui sache lire ce document : 2 pour un pointeur, 3 pour des tirets, 4 pour une ombre, une forme récente, une bulle ou un texte mis en forme, 5 pour une zone remplie, 6 pour une image ajoutée ou tournée, une annotation tournée ou un groupe, 7 pour un trait relié, un tampon, une loupe, un projecteur, une annotation masquée ou verrouillée, une bande retirée, un cadre autour de l'image ou des étiquettes. Un CROW plus ancien dit alors « trop récent » et non « abîmé ».
    pub fn format_version(&self) -> i32 {
        let own = if self.source.cuts.is_some() || self.finish.is_some() || self.tags.is_some() || self.guide.is_some() { 7 } else if self.source.turns == 0 && !self.source.mirrored { 1 } else { 6 };
        self.items.iter().map(|a| a.version()).fold(own, i32::max)
    }

    /// Avec ces étiquettes, nettoyées et sans double.
    pub fn tagged<S: AsRef<str>>(&self, tags: impl IntoIterator<Item = S>) -> Document {
        let mut list: Vec<String> = vec![];
        for tag in tags {
            let mut room = Self::MAX_TAG;
            let tag: String = tag.as_ref().trim().chars().take_while(|c| { let fits = c.len_utf16() <= room; room = room.saturating_sub(c.len_utf16()); fits }).collect();
            if !tag.is_empty() && list.len() < Self::MAX_TAGS && !list.iter().any(|t| t.to_lowercase() == tag.to_lowercase()) { list.push(tag); }
        }
        Document { tags: (!list.is_empty()).then_some(list), ..self.clone() }
    }

    /// Taille de l'image finale, cadre et ombre compris.
    pub fn size(&self) -> (i32, i32) {
        let f = self.finish.unwrap_or(Finish::NONE);
        let side = |v: i32| round((v + 2 * f.margin()) as f64 * f.scale).clamp(1.0, MAX_SIDE as f64) as i32;
        (side(self.crop.width), side(self.crop.height))
    }

    /// Le même, dont l'image de sortie tient dans ce que CROW sait relire : un cadre agrandi garderait sinon l'échelle choisie pour un petit.
    pub fn bounded(mut self) -> Document {
        let (w, h) = self.size();
        if let Some(f) = &mut self.finish && w as i64 * h as i64 > MAX_PIXELS {
            let (most, margin) = (MAX_PIXELS as f64, 2.0 * f.margin() as f64);
            let pixels = (self.crop.width as f64 + margin) * (self.crop.height as f64 + margin);
            f.scale = if pixels > most { 0.999 * (most / pixels).sqrt() } else { (most / 2.0 / pixels).sqrt().max(1.0) }; // 0,999 : les côtés sont arrondis
        }
        self
    }

    /// Cadre de l'image entière.
    pub fn whole(&self) -> PixelRect { PixelRect::new(0, 0, self.source.width, self.source.height) }

    /// Rang parmi les étapes, à partir de 1 : supprimer une étape renumérote les suivantes.
    pub fn number_of(&self, step: Guid) -> usize { self.items.iter().filter(|a| a.is_step()).take_while(|a| a.id != step).count() + 1 }

    pub fn find(&self, id: Guid) -> Option<&Arc<Annotation>> { self.items.iter().find(|a| a.id == id) }
    pub fn index_of(&self, id: Guid) -> Option<usize> { self.items.iter().position(|a| a.id == id) }
    /// Empreintes et fichiers des images ajoutées, chacun une fois.
    pub fn pictures(&self) -> Vec<(&str, &crate::Png)> {
        let mut all: Vec<(&str, &crate::Png)> = vec![];
        for a in &self.items { if let Kind::Picture { sha256, png, .. } = &a.kind && !all.iter().any(|(s, _)| s == sha256) { all.push((sha256, png)); } }
        all
    }
}
