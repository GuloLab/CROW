//! Ce que la fenêtre de l'éditeur décide sans y toucher : place de l'image, groupes repliés, réglages offerts, noms.
use crate::{Annotation, Bitmap, Color, Document, EffectKind, Finish, Kind, PixelRect, Point, Rect, ShapeKind, Vector, document::MAX_PIXELS, editing::{self, knob}, geom::{pt, vec2}, pen::{self, Pen, line, rectangle}, render, selection::{AMBER, INK}, sensitive::SensitiveKind, session::{KNOB_REACH, Session, Tool, hides}, strings::*};
use skia_safe::{AlphaType, Canvas, ColorType, FilterMode, ImageInfo, Paint, PaintStyle, PathEffect, PictureRecorder, SamplingOptions, surfaces};

/// Rayon de prise d'une poignée, à l'écran.
pub const HANDLE_REACH: f64 = 8.0;
pub const MIN_ZOOM: f64 = 0.1;
pub const MAX_ZOOM: f64 = 8.0;

/// Où l'image se trouve dans sa surface, en pixels physiques. À 100 %, un pixel de l'image vaut un pixel de l'écran.
#[derive(Clone, Debug)]
pub struct View {
    zoom: f64,
    /// Coin du cadre, en pixels entiers : l'image reste nette.
    origin: Vector,
    /// Ajustée à la fenêtre jusqu'au prochain zoom.
    fitted: bool,
    size: Vector,
    corner: Option<Point>,
    extent: Vector,
}

impl Default for View { fn default() -> Self { View { zoom: 1.0, origin: vec2(0.0, 0.0), fitted: true, size: vec2(0.0, 0.0), corner: None, extent: vec2(1.0, 1.0) } } }

impl View {
    pub fn zoom(&self) -> f64 { self.zoom }
    pub fn origin(&self) -> Vector { self.origin }
    pub fn size(&self) -> Vector { self.size }
    pub fn middle(&self) -> Point { pt(self.size.x / 2.0, self.size.y / 2.0) }

    /// Ce document, dans une surface de cette taille. L'image ne bouge pas quand le cadre change.
    pub fn show(&mut self, d: &Document, size: (u32, u32)) {
        let margin = d.finish.map_or(0, |f| f.margin());
        let corner = pt((d.crop.x - margin) as f64, (d.crop.y - margin) as f64);
        if let Some(old) = self.corner.replace(corner) { self.origin = self.origin + (corner - old) * self.zoom; }
        self.extent = vec2((d.crop.width + 2 * margin) as f64, (d.crop.height + 2 * margin) as f64);
        self.size = vec2(size.0 as f64, size.1 as f64);
        self.place();
    }
    /// Image entière visible, sans jamais l'agrandir.
    pub fn fit(&mut self) { self.fitted = true; self.place(); }
    /// `at` : point de la surface qui ne doit pas bouger.
    pub fn set_zoom(&mut self, zoom: f64, at: Point) {
        let fixed = self.to_image(at);
        self.fitted = false;
        let zoom = zoom.clamp(MIN_ZOOM, MAX_ZOOM);
        self.zoom = if (zoom - zoom.round()).abs() < 0.01 { zoom.round() } else { zoom }; // retombe juste sur 100 % malgré les arrondis
        self.origin = at.to_vector() - (fixed - self.corner()) * self.zoom;
        self.place();
    }
    pub fn pan(&mut self, by: Vector) { self.origin = self.origin + by; self.place(); }

    /// Point de la surface → pixel de l'image d'origine.
    pub fn to_image(&self, at: Point) -> Point { self.corner() + (at.to_vector() - self.origin) / self.zoom }
    pub fn from_image(&self, p: Point) -> Point { ((p - self.corner()) * self.zoom + self.origin).to_point() }

    fn corner(&self) -> Point { self.corner.unwrap_or(pt(0.0, 0.0)) }
    /// Centre l'image si elle tient dans la surface, sinon empêche de la faire sortir.
    fn place(&mut self) {
        if self.fitted { self.zoom = (self.size.x / self.extent.x).min(self.size.y / self.extent.y).clamp(MIN_ZOOM, 1.0); }
        let along = |at: f64, view: f64, size: f64| (if size <= view { (view - size) / 2.0 } else { at.clamp(view - size, 0.0) }).round();
        self.origin = vec2(along(self.origin.x, self.size.x, self.extent.x * self.zoom), along(self.origin.y, self.size.y, self.extent.y * self.zoom));
    }
}

/// Ce que montre la surface : le document, et par-dessus, sans en faire partie, le cadre à régler, les poignées et les alignements.
pub struct Scene<'a> {
    shown: &'a Document,
    image: &'a Bitmap,
    view: &'a View,
    /// Échelle de l'écran : les poignées gardent leur taille.
    scale: f64,
    back: Color,
    /// Cadre en cours de réglage : le reste de l'image est assombri.
    frame: Option<PixelRect>,
    /// Annotation seule choisie : elle montre sa poignée de rotation.
    chosen: Option<&'a Annotation>,
    handles: Vec<Point>,
    /// Annotations choisies ensemble, formes reliées, et cadre en cours de tracé.
    marks: Vec<Rect>,
    guides: &'a [(Point, Point)],
}

impl<'a> Scene<'a> {
    /// `shown` : [`Session::shown`].
    pub fn of(s: &'a Session, shown: &'a Document, view: &'a View, scale: f64, back: Color) -> Scene<'a> {
        let chosen = s.selection();
        let marks = if chosen.len() > 1 { chosen } else { s.linked() }.into_iter().filter_map(|a| box_of(a)).chain(s.marquee()).collect();
        Scene { shown, image: s.image(), view, scale, back, frame: s.frame(), chosen: s.selected().filter(|_| s.typing().is_none() && s.frame().is_none()).map(|a| &**a), handles: s.handles(), marks, guides: s.guides() }
    }

    /// Dessine toute la surface, en RGBA. Par bandes, chacune dans son fil : c'est ce qui garde un geste fluide sur un grand écran.
    pub fn paint(&self, to: &mut [u8]) {
        let (w, h) = (self.view.size.x as i32, self.view.size.y as i32);
        let mut recorder = PictureRecorder::new();
        self.draw(recorder.begin_recording(skia_safe::Rect::from_wh(w as f32, h as f32), false));
        let picture = recorder.finish_recording_as_picture(None).expect("dessin");
        let strips = std::thread::available_parallelism().map_or(4, |n| n.get()).min(12) as i32;
        let tall = (h + strips - 1) / strips;
        std::thread::scope(|threads| for (i, strip) in to.chunks_mut((tall * w * 4) as usize).enumerate() {
            let picture = &picture;
            threads.spawn(move || {
                let info = ImageInfo::new((w, strip.len() as i32 / (w * 4)), ColorType::RGBA8888, AlphaType::Premul, None);
                if let Some(mut surface) = surfaces::wrap_pixels(&info, strip, None, None) { surface.canvas().translate((0, -(i as i32) * tall)).draw_picture(picture, None, None); }
            });
        });
    }

    fn draw(&self, c: &Canvas) {
        let (zoom, margin, crop) = (self.view.zoom, self.shown.finish.map_or(0, |f| f.margin()) as f32, self.shown.crop);
        c.clear(self.back.to_u32());
        c.save();
        c.translate(pen::sk_point(self.view.origin.to_point()));
        c.scale((zoom as f32, zoom as f32));
        c.translate((margin, margin));
        render::draw_finish(c, self.shown);
        // Entre 100 et 200 %, des pixels visibles seraient de tailles inégales.
        render::draw(c, self.shown, self.image, if zoom > 1.0 && zoom < 2.0 { SamplingOptions::from(FilterMode::Linear) } else { render::viewed(zoom) });
        c.restore();

        let (from, px) = (|p| self.view.from_image(p), self.scale);
        let on_screen = |r: Rect| Rect::between(from(r.top_left()), from(r.bottom_right()));
        let edge = |r: Rect| { // visible sur tout fond
            let mut p = Paint::default();
            p.set_style(PaintStyle::Stroke).set_stroke_width(px as f32).set_anti_alias(true).set_color(Color::BLACK);
            c.draw_rect(pen::sk_rect(r), &p);
            p.set_color(Color::WHITE).set_path_effect(PathEffect::dash(&[4.0 * px as f32, 4.0 * px as f32], 0.0));
            c.draw_rect(pen::sk_rect(r), &p);
        };
        if let Some(f) = self.frame {
            c.save();
            c.clip_path(&rectangle(on_screen(f.to_rect())), skia_safe::ClipOp::Difference, true);
            c.draw_path(&rectangle(on_screen(crop.to_rect())), &pen::solid(Color::argb(0x99, 0, 0, 0)));
            c.restore();
            edge(on_screen(f.to_rect()));
        }
        for m in &self.marks { edge(on_screen(*m)); }
        for (a, b) in self.guides { for (color, width) in [(INK, 3.0), (AMBER, 1.0)] { pen::draw(c, None, Some(&Pen::new(color, width * px)), &line(from(*a), from(*b))); } }
        let black = Pen::new(Color::BLACK, 1.5 * px);
        let dot = |at: Point, radius: f64, fill: Color, pen: Option<&Pen>| { let r = vec2(radius * px, radius * px); pen::draw(c, Some(fill), pen, &pen::ellipse(Rect::between(at - r, at + r))); };
        let reach = KNOB_REACH * HANDLE_REACH * px;
        if let Some((a, at)) = self.chosen.and_then(|a| Some((a, from(knob(a, reach / zoom, crop)?)))) {
            pen::draw(c, None, Some(&black), &line(at, at + (from(editing::center(a)) - at).normalized() * reach));
            dot(at, 6.0, Color::WHITE, Some(&black));
            dot(at, 2.0, Color::BLACK, None); // se distingue des autres poignées
        }
        for h in &self.handles { dot(from(*h), 5.0, Color::WHITE, Some(&black)); }
    }
}

/// Largeur d'un groupe d'outils replié ; un groupe plus étroit ne se replie jamais.
pub const FOLDED: f64 = 84.0;
/// Groupes à replier pour tenir dans cette largeur. `groups` : largeur de chacun ouvert, et son ordre de repli.
pub fn fold(groups: &[(f64, i32)], width: f64) -> Vec<bool> {
    let mut folded = vec![false; groups.len()];
    let mut total: f64 = groups.iter().map(|g| g.0).sum();
    let mut order: Vec<usize> = (0..groups.len()).collect();
    order.sort_by_key(|i| groups[*i].1);
    for i in order {
        if total <= width { break; }
        if groups[i].0 <= FOLDED { continue; }
        folded[i] = true;
        total -= groups[i].0 - FOLDED;
    }
    folded
}

/// Réglages offerts pour l'annotation choisie, sinon pour l'outil.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Offers { pub kind: Tool, pub bubble: bool, pub text: bool, pub effect: bool, pub crop: bool, pub stamp: bool, pub lens: bool, /** Projecteur : sa force est en pour cent. */ pub spot: bool, pub line: bool, pub fill: bool, pub colors: bool }

impl Offers {
    pub fn of(s: &Session) -> Offers {
        use Tool::*;
        let selected = s.selected();
        let kind = selected.map_or(s.tool(), |a| kind_of(a));
        let (bubble, effect, crop, stamp, lens) = (matches!(kind, Bubble | OvalBubble), kind == Effect, kind == Crop, kind == Stamp, kind == Lens);
        let text = bubble || kind == Text;
        let bare = selected.is_some_and(|a| matches!(a.kind, Kind::Pointer { .. } | Kind::Picture { .. })) || matches!(kind, Piece | Strip);
        let line = !(bare || text || stamp || matches!(kind, Step | Highlighter | Redact | Effect | Crop | Eraser | Fill));
        let fill = text || line && !matches!(kind, Lens | Arrow | DoubleArrow | Line | Pen);
        Offers { kind, bubble, text, effect, crop, stamp, lens, spot: effect && s.looks().effect.kind == EffectKind::Spotlight, line, fill, colors: !(effect || crop || bare || kind == Eraser) }
    }
    pub fn thickness(&self) -> bool { self.line || self.kind == Tool::Highlighter }
    pub fn dash(&self) -> bool { self.line && !self.lens }
    pub fn shadow(&self) -> bool { self.line || self.text || self.stamp || self.kind == Tool::Step }
    /// Un masque est toujours opaque, un surligneur toujours transparent.
    pub fn opacity(&self) -> bool { self.shadow() || self.kind == Tool::Fill }
    pub fn header(&self) -> &'static str { if self.text { TOOL_TEXT } else if self.effect { EDITOR_EFFECT } else if self.crop { GROUP_CROP } else if self.stamp { TOOL_STAMP } else if self.lens { TOOL_LENS } else { GROUP_STYLE } }
    /// La couleur d'une bulle est aussi celle de son texte.
    pub fn color_name(&self) -> &'static str { if self.kind == Tool::Text { TOOL_TEXT } else if self.fill && !self.bubble { EDITOR_OUTLINE } else { EDITOR_COLOR } }
}

/// Dans l'ordre de [`Tool`].
pub const TOOLS: [Tool; 26] = { use Tool::*; [Select, Arrow, Line, Rectangle, Ellipse, Text, Step, Pen, Highlighter, Redact, Effect, Crop, DoubleArrow, RoundedRectangle, Triangle, Diamond, Hexagon, Star, Bubble, OvalBubble, Eraser, Fill, Piece, Stamp, Lens, Strip] };
const TOOL_NAMES: [&str; 26] = [TOOL_SELECT, TOOL_ARROW, TOOL_LINE, TOOL_RECTANGLE, TOOL_ELLIPSE, TOOL_TEXT, TOOL_STEP, TOOL_PEN, TOOL_HIGHLIGHTER, TOOL_REDACT, TOOL_EFFECT, TOOL_CROP, TOOL_DOUBLE_ARROW, TOOL_ROUNDED_RECTANGLE, TOOL_TRIANGLE, TOOL_DIAMOND, TOOL_HEXAGON, TOOL_STAR, TOOL_BUBBLE, TOOL_OVAL_BUBBLE, TOOL_ERASER, TOOL_FILL, TOOL_PIECE, TOOL_STAMP, TOOL_LENS, TOOL_STRIP];
/// Dans l'ordre de `StampKind`.
pub const STAMP_NAMES: [&str; 8] = [STAMP_CHECK, STAMP_CROSS, STAMP_WARNING, STAMP_QUESTION, STAMP_INFO, STAMP_STAR, STAMP_HEART, STAMP_BOLT];

/// Outil que choisit cette lettre.
pub fn tool_for(key: char) -> Option<Tool> {
    use Tool::*;
    Some(match key {
        's' => Select, 'd' => Pen, 'h' => Highlighter, 'g' => Eraser, 'v' => Fill, 't' => Text, 'n' => Step, 'm' => Redact, 'p' => Effect, 'k' => Stamp, 'z' => Lens, 'c' => Crop, 'o' => Piece, 'x' => Strip,
        'l' => Line, 'f' => Arrow, 'r' => Rectangle, 'e' => Ellipse, 'b' => Bubble,
        _ => return None,
    })
}

/// Outil qui pose cette annotation.
pub fn kind_of(a: &Annotation) -> Tool {
    match &a.kind {
        Kind::Arrow { both, .. } => if *both { Tool::DoubleArrow } else { Tool::Arrow },
        Kind::Text { balloon, .. } => match balloon { Some(b) if b.oval => Tool::OvalBubble, Some(_) => Tool::Bubble, None => Tool::Text },
        Kind::Shape { shape, .. } => match shape { ShapeKind::Line => Tool::Line, ShapeKind::Rectangle => Tool::Rectangle, ShapeKind::Ellipse => Tool::Ellipse, ShapeKind::RoundedRectangle => Tool::RoundedRectangle, ShapeKind::Triangle => Tool::Triangle, ShapeKind::Diamond => Tool::Diamond, ShapeKind::Hexagon => Tool::Hexagon, ShapeKind::Star => Tool::Star },
        Kind::Stamp { .. } => Tool::Stamp,
        Kind::Lens { .. } => Tool::Lens,
        Kind::Patch { .. } => Tool::Fill,
        Kind::Step { .. } => Tool::Step,
        Kind::Redaction { .. } => Tool::Redact,
        Kind::Effect { .. } => Tool::Effect,
        Kind::Stroke { highlighter, .. } => if *highlighter { Tool::Highlighter } else { Tool::Pen },
        Kind::Pointer { .. } | Kind::Picture { .. } => Tool::Select,
    }
}

/// Annotation dite en quelques mots.
pub fn name_of(d: &Document, a: &Annotation) -> String {
    match &a.kind {
        Kind::Text { text, .. } if !text.trim().is_empty() => {
            let one = text.trim().replace("\r\n", " ").replace(['\n', '\r'], " ");
            if one.chars().count() > 40 { one.chars().take(40).chain(['…']).collect() } else { one }
        }
        Kind::Step { .. } => format!("{TOOL_STEP} {}", d.number_of(a.id)),
        Kind::Effect { effect, .. } => match effect { EffectKind::Blur => EFFECT_BLUR, EffectKind::Pixelate => EFFECT_PIXELATE, EffectKind::Spotlight => EFFECT_SPOTLIGHT }.into(),
        Kind::Stamp { stamp, .. } => STAMP_NAMES[*stamp as usize].into(),
        Kind::Pointer { .. } => POINTER.into(),
        Kind::Picture { .. } => PICTURE.into(),
        _ => TOOL_NAMES[kind_of(a) as usize].split(',').next().unwrap_or_default().into(), // sans la mise en garde
    }
}

/// Purger supprimerait quelque chose.
pub fn can_purge(d: &Document) -> bool { d.crop != d.whole() || d.source.cuts.is_some() || d.items.iter().any(|a| a.is_redaction()) }

/// Un masque posé, déplacé ou retiré, un nouveau cadre : ce que l'index sait du texte de l'image ne vaut plus.
pub fn hides_otherwise(old: &Document, now: &Document) -> bool {
    old.crop != now.crop || old.source != now.source || !old.items.iter().filter(|a| hides(a)).eq(now.items.iter().filter(|a| hides(a)))
}

/// Échelle de sortie que la mémoire supporte.
pub fn usable_scale(crop: PixelRect, scale: f64) -> f64 {
    let pixels = crop.width as f64 * crop.height as f64;
    scale.clamp(Finish::MIN_SCALE, Finish::MAX_SCALE.min((MAX_PIXELS as f64 / 2.0 / pixels).sqrt().max(1.0)))
}

/// Valeurs d'une liste, et rang de celle-ci, ajoutée si une poignée l'a rendue inhabituelle : sinon, rien ne serait choisi.
pub fn offered(usual: &[f64], value: f64) -> (Vec<f64>, usize) {
    let mut all = usual.to_vec();
    if !all.contains(&value) { all.push(value); all.sort_by(f64::total_cmp); }
    let at = all.iter().position(|v| *v == value).unwrap_or(0);
    (all, at)
}

/// Opacité d'une couleur, en pour cent.
pub fn percent_of(c: Color) -> f64 { crate::geom::round(c.a as f64 / 2.55) }

/// Données sensibles trouvées, par sorte : « Adresse e-mail (2), Téléphone (1) ».
pub fn told(found: &[SensitiveKind]) -> String {
    use SensitiveKind::*;
    [(Email, SENSITIVE_EMAIL), (Phone, SENSITIVE_PHONE), (Card, SENSITIVE_CARD), (Iban, SENSITIVE_IBAN), (SocialNumber, SENSITIVE_SOCIAL), (Address, SENSITIVE_ADDRESS), (Secret, SENSITIVE_SECRET)].into_iter()
        .filter_map(|(kind, name)| { let n = found.iter().filter(|k| **k == kind).count(); (n > 0).then(|| format!("{name} ({n})")) }).collect::<Vec<_>>().join(", ")
}

/// Cadre d'une annotation à montrer, en pixels de l'image.
pub fn box_of(a: &Annotation) -> Option<Rect> { Some(render::outline_bounds(a)).filter(|b| !b.is_empty()) }
