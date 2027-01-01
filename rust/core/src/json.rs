//! Document ↔ JSON (ARCH § 9.1). Un projet peut venir d'ailleurs : tout ce qui n'est pas prévu est refusé. Même écriture que le C#.
use crate::{Annotation, Document, Fault, Finish, GuideStep, Kind, Png, Result, ShapeKind, annotation::is_default, document::{MAX_PIXELS, MAX_SIDE, utf16_len}, patch::Mask};
use serde::{Deserialize, Deserializer, Serialize, Serializer, de::DeserializeOwned, ser::{Error, SerializeMap}};
use serde_json::value::RawValue;
use std::{collections::{HashMap, HashSet}, sync::Arc};

/// Un nombre entier s'écrit sans décimale. Infini ou indéfini : refusé, il serait relu comme un fichier abîmé.
pub(crate) fn number<S: Serializer>(v: &f64, s: S) -> std::result::Result<S::Ok, S::Error> {
    if !v.is_finite() { return Err(S::Error::custom("nombre")); }
    if v.fract() == 0.0 && v.abs() < 1e15 { s.serialize_i64(*v as i64) } else { s.serialize_f64(*v) }
}
struct Number(f64);
impl Serialize for Number { fn serialize<S: Serializer>(&self, s: S) -> std::result::Result<S::Ok, S::Error> { number(&self.0, s) } }

impl Serialize for Document {
    fn serialize<S: Serializer>(&self, s: S) -> std::result::Result<S::Ok, S::Error> {
        let mut m = s.serialize_map(None)?;
        m.serialize_entry("source", &self.source)?;
        m.serialize_entry("crop", &self.crop)?;
        m.serialize_entry("items", &self.items.iter().map(Arc::as_ref).collect::<Vec<_>>())?;
        m.serialize_entry("formatVersion", &self.format_version())?;
        m.serialize_entry("captured", &self.captured)?;
        if let Some(v) = &self.finish { m.serialize_entry("finish", v)?; }
        if let Some(v) = &self.tags { m.serialize_entry("tags", v)?; }
        if let Some(v) = &self.guide { m.serialize_entry("guide", v)?; }
        m.end()
    }
}

impl Serialize for Annotation {
    fn serialize<S: Serializer>(&self, s: S) -> std::result::Result<S::Ok, S::Error> {
        let mut m = s.serialize_map(None)?;
        macro_rules! put { ($($name:literal: $v:expr),*) => {{ $(m.serialize_entry($name, $v)?;)* }} }
        macro_rules! some { ($($name:literal: $v:expr),*) => {{ $(if !is_default($v) { m.serialize_entry($name, $v)?; })* }} } // absent s'il ne sert pas
        put!("type": match self.kind { // en premier : le C# l'exige
            Kind::Arrow { .. } => "arrow", Kind::Shape { .. } => "shape", Kind::Text { .. } => "text", Kind::Step { .. } => "step", Kind::Stroke { .. } => "stroke", Kind::Redaction { .. } => "redaction",
            Kind::Effect { .. } => "effect", Kind::Pointer { .. } => "pointer", Kind::Patch { .. } => "patch", Kind::Picture { .. } => "picture", Kind::Stamp { .. } => "stamp", Kind::Lens { .. } => "lens",
        });
        match &self.kind {
            Kind::Arrow { both, .. } => some!("both": both),
            Kind::Shape { shape, .. } => put!("kind": shape),
            Kind::Text { at, text, font, size, bold, italic, align, balloon } => { put!("at": at, "text": text, "font": font, "size": &Number(*size)); some!("bold": bold, "italic": italic, "align": align, "balloon": balloon) }
            Kind::Step { at, size } => put!("at": at, "size": &Number(*size)),
            Kind::Stroke { highlighter, points } => put!("highlighter": highlighter, "points": &points[..]),
            Kind::Redaction { .. } => {}
            Kind::Effect { effect, strength, .. } => put!("kind": effect, "strength": &Number(*strength)),
            Kind::Pointer { png, .. } | Kind::Patch { png, .. } => put!("png": &base64(png.bytes())),
            Kind::Picture { sha256, mirrored, .. } => { put!("sha256": sha256); some!("mirrored": mirrored) }
            Kind::Stamp { stamp, .. } => put!("kind": stamp),
            Kind::Lens { focus, zoom, .. } => put!("focus": focus, "zoom": &Number(*zoom)),
        }
        if let Some((from, to)) = self.span() { put!("from": &from, "to": &to); }
        let (start, end) = self.links();
        some!("start": &start, "end": &end);
        put!("id": &self.id, "style": &self.style);
        if self.angle != 0.0 { put!("angle": &Number(self.angle)); }
        some!("group": &self.group, "hidden": &self.hidden, "locked": &self.locked);
        m.end()
    }
}

/// Échoue si une valeur n'est pas un nombre : mieux vaut ne pas enregistrer que d'écrire un projet illisible.
pub fn write(document: &Document) -> Result<Vec<u8>> { serde_json::to_vec(document).map_err(|_| Fault::Damaged("Document impossible à écrire.")) }

pub fn read(utf8: &[u8]) -> Result<Document> {
    // Version lue d'abord : un format plus récent n'est pas un fichier abîmé.
    #[derive(Deserialize)]
    struct Version { #[serde(rename = "formatVersion")] number: i64 }
    match serde_json::from_slice(utf8) {
        Ok(Version { number }) if number > Document::CURRENT_VERSION as i64 && number <= i32::MAX as i64 => return Err(Fault::Newer),
        Ok(Version { number: 1..=7 }) => {}
        _ => return damaged(),
    }
    let Ok(root) = serde_json::from_slice(utf8) else { return damaged() };
    let mut r = Fields(root);
    r.0.remove("formatVersion");
    let d = Document {
        source: r.required("source")?,
        crop: r.required("crop")?,
        items: r.required::<Vec<Item>>("items")?.into_iter().map(|i| i.0).collect(),
        captured: r.optional("captured")?,
        finish: r.optional("finish")?,
        tags: r.optional("tags")?,
        guide: r.optional("guide")?,
    };
    r.end()?;
    checked(d)
}

fn damaged<T>() -> Result<T> { Err(Fault::Damaged("Document illisible.")) }

/// Champs d'un objet, retirés à mesure : ce qui reste n'est pas prévu, et serait perdu à l'enregistrement.
/// Gardés en texte jusqu'à leur lecture : un arbre de valeurs prendrait cent fois la place du fichier, et un fichier piégé toute la mémoire.
struct Fields<'a>(HashMap<String, &'a RawValue>);
impl Fields<'_> {
    fn required<T: DeserializeOwned>(&mut self, name: &str) -> Result<T> { self.0.remove(name).and_then(|v| serde_json::from_str(v.get()).ok()).map_or_else(damaged, Ok) }
    fn optional<T: DeserializeOwned + Default>(&mut self, name: &str) -> Result<T> { if self.0.contains_key(name) { self.required(name) } else { Ok(T::default()) } }
    fn png(&mut self) -> Result<Png> { let text: String = self.required("png")?; from_base64(&text).map(Png::new).map_or_else(damaged, Ok) }
    fn end(self) -> Result<()> { if self.0.is_empty() { Ok(()) } else { damaged() } }
}

/// Lue dès qu'elle est trouvée : la première mauvaise arrête la lecture.
struct Item(Arc<Annotation>);
impl<'de> Deserialize<'de> for Item {
    fn deserialize<D: Deserializer<'de>>(d: D) -> std::result::Result<Item, D::Error> { annotation(<&RawValue>::deserialize(d)?).map(|a| Item(Arc::new(a))).map_err(|_| serde::de::Error::custom("annotation")) }
}

fn annotation(v: &RawValue) -> Result<Annotation> {
    let Ok(map) = serde_json::from_str(v.get()) else { return damaged() };
    let mut r = Fields(map);
    let kind: String = r.required("type")?;
    let kind = match kind.as_str() {
        "text" => Kind::Text { at: r.required("at")?, text: r.required("text")?, font: r.required("font")?, size: r.required("size")?, bold: r.optional("bold")?, italic: r.optional("italic")?, align: r.optional("align")?, balloon: r.optional("balloon")? },
        "step" => Kind::Step { at: r.required("at")?, size: r.required("size")? },
        "stroke" => Kind::Stroke { highlighter: r.required("highlighter")?, points: r.required::<Vec<_>>("points")?.into() },
        other => {
            let (from, to, start, end) = (r.required("from")?, r.required("to")?, r.optional("start")?, r.optional("end")?);
            let kind = match other {
                "arrow" => Kind::Arrow { from, to, both: r.optional("both")?, start, end },
                "shape" => Kind::Shape { shape: r.required("kind")?, from, to, start, end },
                _ if start.is_some() || end.is_some() => return damaged(),
                "redaction" => Kind::Redaction { from, to },
                "effect" => Kind::Effect { effect: r.required("kind")?, from, to, strength: r.required("strength")? },
                "pointer" => Kind::Pointer { from, to, png: r.png()? },
                "patch" => Kind::Patch { from, to, png: r.png()? },
                "picture" => Kind::Picture { from, to, sha256: r.required("sha256")?, mirrored: r.optional("mirrored")?, png: Png::default() },
                "stamp" => Kind::Stamp { stamp: r.required("kind")?, from, to },
                "lens" => Kind::Lens { from, to, focus: r.required("focus")?, zoom: r.required("zoom")? },
                _ => return damaged(),
            };
            if matches!(kind, Kind::Shape { shape, .. } if shape != ShapeKind::Line) && (start.is_some() || end.is_some()) { return damaged(); }
            kind
        }
    };
    let id = if r.0.contains_key("id") { r.required("id")? } else { crate::Guid::new() };
    let a = Annotation { id, style: r.required("style")?, angle: r.optional("angle")?, group: r.optional("group")?, hidden: r.optional("hidden")?, locked: r.optional("locked")?, kind };
    r.end()?;
    Ok(a)
}

/// Valeurs que le rendu ou la sélection ne supporteraient pas.
fn checked(d: Document) -> Result<Document> {
    let no = |why| Err(Fault::Damaged(why));
    let s = &d.source;
    if s.width <= 0 || s.height <= 0 || !(0..=3).contains(&s.turns) || d.crop.is_empty() || d.crop.intersect(d.whole()) != d.crop { return no("Image ou cadre invalide."); }
    let (mut w, mut h) = (s.width as i64, s.height as i64);
    for c in s.cuts.iter().flatten().rev() { // de la dernière à la première : la taille grandit
        if !(1..=100_000).contains(&c.size) || c.at < 0 || c.at as i64 > if c.rows { h } else { w } { return no("Bande invalide."); }
        if c.rows { h += c.size as i64 } else { w += c.size as i64 }
        if w > 1_000_000 || h > 1_000_000 { return no("Bande invalide."); }
    }
    if w.max(h) > MAX_SIDE as i64 || w * h > MAX_PIXELS { return no("Image trop grande."); } // les zones remplies, décodées plus bas, se mesurent à elle
    if d.finish.is_some_and(|f| !(0..=Finish::MAX_BORDER).contains(&f.border) || !(Finish::MIN_SCALE..=Finish::MAX_SCALE).contains(&f.scale)) { return no("Cadre invalide."); }
    let d = d.bounded(); // jusqu'à la version 0.5.7, CROW enregistrait parfois une sortie trop grande
    if d.tags.as_ref().is_some_and(|t| t.is_empty() || t.len() > Document::MAX_TAGS || t.iter().any(|t| t.trim().is_empty() || utf16_len(t) > Document::MAX_TAG)) { return no("Étiquette invalide."); }
    if d.guide.as_ref().is_some_and(|g| utf16_len(&g.title) > GuideStep::MAX_TITLE || utf16_len(&g.text) > GuideStep::MAX_TEXT || !(1..=GuideStep::MAX_STEPS).contains(&g.number)) { return no("Étape de guide invalide."); }

    let (mut pointers, mut covered, mut ids) = (0, 0i64, HashSet::new());
    for a in &d.items {
        let far = |points: &[crate::Point]| points.iter().any(|p| p.x.abs() > 1e6 || p.y.abs() > 1e6);
        let wrong = a.style.thickness < 0.0 || a.angle.abs() > 360.0 || a.angle != 0.0 && (!a.can_turn() || matches!(a.kind, Kind::Stroke { .. })) || match &a.kind {
            Kind::Text { at, size, balloon, .. } => !(*size > 0.0 && *size <= 10_000.0) || balloon.is_some_and(|b| far(&[*at, b.tail])),
            Kind::Step { size, .. } => *size <= 0.0,
            Kind::Effect { strength, .. } => *strength <= 0.0,
            Kind::Lens { from, to, focus, zoom } => !(1.0..=20.0).contains(zoom) || far(&[*from, *to, *focus]),
            Kind::Stroke { points, .. } => points.is_empty(),
            _ => false,
        };
        if wrong { return no("Annotation invalide."); }
        match &a.kind {
            Kind::Pointer { png, .. } => {
                pointers += 1;
                if pointers > 1000 { return no("Trop de pointeurs."); } // chacun peut occuper 1 Mo une fois décodé
                png.image(crate::bitmap::POINTER_SIDE, crate::bitmap::POINTER_SIDE as u64 * crate::bitmap::POINTER_SIDE as u64)?;
            }
            Kind::Patch { png, .. } => {
                let mask = Mask::of(png, d.source.width, d.source.height)?;
                covered += mask.width as i64 * mask.height as i64;
                if covered > 4_000_000_000 { return no("Trop de zones."); } // un bit par pixel : 500 Mo
            }
            _ => {}
        }
        if !ids.insert(a.id) { return no("Identifiant en double."); }
    }
    Ok(d)
}


const ALPHABET: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
fn base64(bytes: &[u8]) -> String {
    bytes.chunks(3).flat_map(|c| {
        let n = (c[0] as u32) << 16 | (*c.get(1).unwrap_or(&0) as u32) << 8 | *c.get(2).unwrap_or(&0) as u32;
        (0..4).map(move |i| if i <= c.len() { ALPHABET[(n >> (18 - 6 * i) & 63) as usize] as char } else { '=' })
    }).collect()
}
fn from_base64(text: &str) -> Option<Vec<u8>> {
    let body = text.as_bytes();
    if body.len() % 4 != 0 { return None; }
    let end = body.len() - body.iter().rev().take(2).take_while(|b| **b == b'=').count();
    let mut out = Vec::with_capacity(body.len() / 4 * 3);
    for c in body[..end].chunks(4) {
        let mut n = 0u32;
        for b in c { n = n << 6 | ALPHABET.iter().position(|a| a == b)? as u32; }
        n <<= 6 * (4 - c.len());
        if c.len() == 1 { return None; }
        out.extend_from_slice(&n.to_be_bytes()[1..c.len()]);
    }
    Some(out)
}
