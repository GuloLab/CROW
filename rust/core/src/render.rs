//! Le seul rendu du document : l'éditeur et l'export passent par lui (ARCH § 8.3). Une unité vaut un pixel de l'image.
use crate::{Annotation, Balloon, Bitmap, Color, Cut, Dash, Document, EffectKind, Fault, Kind, PixelRect, Point, Rect, Result, ShapeKind, StampKind, Style, TextAlign, Vector,
    bitmap::{POINTER_SIDE, Png}, document::{ImageRef, MAX_PIXELS, MAX_SIDE}, editing, effects, geom::{pt, round, vec2}, patch::Mask, pen::{self, Pen, add_polygon, bounds, draw as stroke, ellipse, line, polygon, rectangle, rounded, sk_point, sk_rect, solid}, text::{self, Boldness, DEFAULT_FONT}};
use skia_safe::{AlphaType, Canvas, FilterMode, Image, Matrix, MipmapMode, Paint, Path, PathBuilder, PathFillType, PathOp, SamplingOptions, op as path_op, surfaces};
use std::{cell::RefCell, sync::{Arc, LazyLock}};

/// Agrandie, l'image montre ses pixels.
pub fn sharp() -> SamplingOptions { SamplingOptions::from(FilterMode::Nearest) }
/// Réduite ou tournée, elle ne perd aucun pixel.
pub fn smooth() -> SamplingOptions { SamplingOptions::new(FilterMode::Linear, MipmapMode::Linear) }

/// Pour la vue de l'éditeur : nette dès 100 %, et deux fois moins chère que [`smooth`] en dessous.
pub fn viewed(scale: f64) -> SamplingOptions { if scale >= 1.0 { sharp() } else { SamplingOptions::new(FilterMode::Linear, MipmapMode::Nearest) } }

/// Image et annotations, réduites au cadre ; le coin du cadre est en (0, 0).
pub fn draw(c: &Canvas, document: &Document, source: &Bitmap, sampling: SamplingOptions) { draw_oriented(c, document, &oriented(source, &document.source), sampling) }

fn draw_oriented(c: &Canvas, document: &Document, source: &Bitmap, sampling: SamplingOptions) {
    let (crop, whole) = (document.crop, document.whole().to_rect());
    c.save();
    c.clip_path(&rectangle(Rect::new(0.0, 0.0, crop.width as f64, crop.height as f64)), None, true);
    c.translate((-crop.x as f32, -crop.y as f32));
    draw_image(c, source.skia(), whole, sampling);
    let mut lit = false;
    for a in stacked(document).into_iter().filter(|a| !a.hidden) {
        match &a.kind {
            Kind::Effect { effect: EffectKind::Spotlight, strength, .. } => { if !lit { draw_spotlights(c, document, *strength, whole); } lit = true; }
            Kind::Effect { .. } => if let Some((image, at)) = effects::image(a, document, source) { draw_image(c, &image, at.to_rect(), sampling); },
            Kind::Lens { .. } => draw_lens(c, document, a, source),
            Kind::Redaction { .. } => { let r = pixel_box(a).intersect(whole); if !r.is_empty() { c.draw_path(&rectangle(r), &solid(opaque(a.style.color))); } }
            Kind::Patch { from, to, png } => if let Ok(mask) = Mask::of(png, MAX_SIDE, MAX_SIDE) {
                let mut paint = solid(a.style.color); // une image d'opacités prend la couleur du trait
                paint.set_anti_alias(true);
                paint_image(c, &mask.alpha(), Rect::between(*from, *to), sampling, &paint);
            },
            _ => draw_one(c, document, a, sampling),
        }
    }
    c.restore();
}

fn draw_image(c: &Canvas, image: &Image, at: Rect, sampling: SamplingOptions) { let mut p = Paint::default(); p.set_anti_alias(true); paint_image(c, image, at, sampling, &p) }
fn paint_image(c: &Canvas, image: &Image, at: Rect, sampling: SamplingOptions, paint: &Paint) {
    if !at.is_empty() && at.width > 0.0 && at.height > 0.0 { c.draw_image_rect_with_sampling_options(image, None, sk_rect(at), sampling, paint); }
}

/// Document dont le dessin prendrait des minutes ou des gigaoctets. L'utilisateur peut l'ouvrir ; CROW ne le dessine pas de lui-même.
pub fn is_heavy(d: &Document) -> bool {
    let whole = d.whole().to_rect();
    let (mut slow, mut points, mut letters, mut area) = (0, 0, 0, 0.0);
    for a in &d.items {
        match &a.kind {
            Kind::Lens { .. } | Kind::Effect { effect: EffectKind::Spotlight, .. } => slow += 1,
            Kind::Stroke { points: p, .. } => points += p.len(),
            Kind::Text { text, .. } => letters += text.len(),
            Kind::Effect { .. } => { let r = pixel_box(a).intersect(whole); if !r.is_empty() { area += r.width * r.height; } }
            _ => {}
        }
    }
    d.items.len() > 20_000 || slow > 100 || points > 1_000_000 || letters > 200_000 || area > 500_000_000.0
}

/// Annotations de bas en haut : les effets et les zones recouvertes ne touchent que l'image, et rien ne passe au-dessus d'un masque.
pub fn stacked(d: &Document) -> Vec<&Arc<Annotation>> {
    let mut all: Vec<_> = d.items.iter().collect();
    all.sort_by_key(|a| match a.kind { _ if a.is_spotlight() => 1, Kind::Effect { .. } | Kind::Patch { .. } => 0, Kind::Redaction { .. } => 3, _ => 2 }); // tri stable
    all
}

/// Assombrit l'image partout sauf dans les projecteurs, réunis.
fn draw_spotlights(c: &Canvas, d: &Document, strength: f64, whole: Rect) {
    let mut dark = rectangle(whole);
    for a in d.items.iter().filter(|a| a.is_spotlight() && !a.hidden) {
        let r = pixel_box(a);
        if let Some(rest) = path_op(&dark, &rounded(r, (r.width.min(r.height) / 4.0).min(12.0)), PathOp::Difference) { dark = rest; }
    }
    c.draw_path(&dark, &solid(Color::argb(round(strength.clamp(0.0, 100.0) * 2.55) as u8, 0, 0, 0)));
}

/// Ce que la loupe montre est d'abord fondu pixel par pixel, masques compris : l'agrandir ne laisse rien filtrer à leur bord.
fn draw_lens(c: &Canvas, d: &Document, a: &Annotation, source: &Bitmap) {
    let Kind::Lens { from, to, focus, zoom } = a.kind else { return };
    let frame = Rect::between(from, to);
    if frame.width < 1.0 || frame.height < 1.0 { return; }
    let (center, half) = (from + (to - from) / 2.0, vec2(frame.width / 2.0 / zoom, frame.height / 2.0 / zoom));
    let edge = Pen::new(a.style.color, a.style.thickness);
    draw_shadow(c, a);
    if a.is_away_lens() {
        // Part du trajet passée dans l'ellipse.
        let reach = |v: Vector, r: Vector| 1.0 / (v.x * v.x / (r.x * r.x) + v.y * v.y / (r.y * r.y)).sqrt();
        let along = center - focus;
        stroke(c, None, Some(&edge), &line(focus + along * reach(along, half), center - along * reach(along, half * zoom)));
        stroke(c, None, Some(&edge), &ellipse(Rect::between(focus - half, focus + half)));
    }
    let lens = ellipse(frame);
    c.save();
    c.clip_path(&lens, None, true);
    c.draw_path(&rectangle(frame), &solid(Color::WHITE));
    let part = Rect::between(focus - half - vec2(2.0, 2.0), focus + half + vec2(2.0, 2.0)).intersect(d.whole().to_rect());
    if !part.is_empty() && part.width >= 1.0 && part.height >= 1.0 {
        let r = PixelRect::from_edges(part.x as i32, part.y as i32, part.right().ceil() as i32, part.bottom().ceil() as i32);
        let seen = lens_image(d, r, source);
        draw_image(c, seen.skia(), { let at = center + (pt(r.x as f64, r.y as f64) - focus) * zoom; Rect::new(at.x, at.y, r.width as f64 * zoom, r.height as f64 * zoom) }, smooth());
    }
    c.restore();
    stroke(c, None, Some(&edge), &lens);
}

struct Seen { part: PixelRect, source: u32, of: ImageRef, items: Vec<Arc<Annotation>>, image: Bitmap }
struct Turned { source: u32, of: ImageRef, image: Bitmap }
#[derive(Default)]
struct Kept { lenses: Vec<Seen>, turned: Vec<Turned> }
// Ce qui vient d'être montré, et sera redessiné au prochain geste.
thread_local! { static KEPT: RefCell<Kept> = RefCell::default(); }
/// Rend la mémoire, à la fermeture d'un éditeur.
pub fn forget() { KEPT.take(); effects::forget(); }

fn same(a: &[Arc<Annotation>], b: &[Arc<Annotation>]) -> bool { a.len() == b.len() && a.iter().zip(b).all(|(a, b)| Arc::ptr_eq(a, b) || a == b) }

/// Partie du document, sans les loupes.
fn lens_image(d: &Document, part: PixelRect, source: &Bitmap) -> Bitmap {
    let items: Vec<_> = d.items.iter().filter(|a| !a.is_lens()).cloned().collect();
    let id = source.skia().unique_id();
    if let Some(known) = KEPT.with_borrow(|k| k.lenses.iter().find(|s| s.part == part && s.source == id && s.of == d.source && same(&s.items, &items)).map(|s| s.image.clone())) { return known; }
    let image = render(&Document { items: items.clone(), crop: part, finish: None, ..d.clone() }, source);
    KEPT.with_borrow_mut(|k| {
        if k.lenses.len() >= 8 { k.lenses.remove(0); }
        k.lenses.push(Seen { part, source: id, of: d.source.clone(), items, image: image.clone() });
    });
    image
}

/// Pixels entiers touchés par ce cadre : un masque couvre aussi ceux qu'il n'atteint qu'en partie, sans bord lissé.
pub fn pixel_box(a: &Annotation) -> Rect {
    let (from, to) = a.span().expect("cadre");
    let near = |v: f64| v.clamp(-1e6, 1e6); // démesuré, le cadre perdrait sa hauteur dans les arrondis, et le masque ne couvrirait plus rien
    Rect::between(pt(near(from.x.min(to.x)).floor(), near(from.y.min(to.y)).floor()), pt(near(from.x.max(to.x)).ceil(), near(from.y.max(to.y)).ceil()))
}

/// Un masque transparent ne masque rien, même demandé par un projet venu d'ailleurs.
pub fn opaque(c: Color) -> Color { c.with_alpha(255) }

/// Image finale, indépendante du document.
pub fn flatten(d: &Document, source: &Bitmap) -> Bitmap { render(d, &oriented(source, &d.source)) }

/// `source` : déjà dans le sens du document.
fn render(d: &Document, source: &Bitmap) -> Bitmap { on_surface((d.crop.width, d.crop.height), source.is_opaque(), |c| draw_oriented(c, d, source, sharp())) }

fn on_surface(size: (i32, i32), opaque: bool, work: impl FnOnce(&Canvas)) -> Bitmap {
    let info = Bitmap::info(size.0, size.1, opaque);
    let mut surface = surfaces::raster(&if opaque { info } else { info.with_alpha_type(AlphaType::Premul) }, None, None).expect("surface");
    work(surface.canvas());
    Bitmap::from_skia(&surface.image_snapshot()).expect("image")
}

/// Image qui sort de CROW : aplatie, puis encadrée et mise à la taille voulue.
pub fn finished(d: &Document, source: &Bitmap) -> Bitmap {
    let flat = flatten(d, source);
    let Some(f) = d.finish else { return flat };
    let ((width, height), margin) = (d.size(), f.margin() as f64);
    let hollow = f.shadow || f.border > 0 && f.color.a < 255 || !flat.is_opaque();
    on_surface((width, height), !hollow, |c| {
        c.scale(((width as f64 / (d.crop.width as f64 + 2.0 * margin)) as f32, (height as f64 / (d.crop.height as f64 + 2.0 * margin)) as f32));
        c.translate((margin as f32, margin as f32));
        draw_finish(c, d);
        draw_image(c, flat.skia(), Rect::new(0.0, 0.0, d.crop.width as f64, d.crop.height as f64), if f.scale == 1.0 { sharp() } else { smooth() });
    })
}

/// Cadre et ombre autour de l'image visible, dont le coin est en (0, 0).
pub fn draw_finish(c: &Canvas, d: &Document) {
    let Some(f) = d.finish else { return };
    let b = f.border as f64;
    let frame = Rect::new(-b, -b, d.crop.width as f64 + 2.0 * b, d.crop.height as f64 + 2.0 * b);
    if f.shadow {
        for i in 0..9 { let wide = 2.0 * i as f64; c.draw_path(&rounded(frame.offset(vec2(0.0, 4.0)).inflated(wide, wide), wide), &solid(Color::argb(13, 0, 0, 0))); } // de plus en plus large et toujours aussi pâle, comme l'ombre d'une annotation
    }
    if f.border > 0 { c.draw_path(&rectangle(frame), &solid(f.color)); }
}

/// Couleur montrée à cet endroit, annotations et masques compris : jamais celle qu'un masque cache. Aucune hors du cadre.
pub fn color_at(d: &Document, source: &Bitmap, at: Point) -> Option<Color> {
    let (x, y) = (at.x.clamp(-1.0, 1e6).floor() as i32, at.y.clamp(-1.0, 1e6).floor() as i32);
    if !d.crop.contains(x, y) { return None; }
    let c = Color::from_u32(flatten(&Document { crop: PixelRect::new(x, y, 1, 1), ..d.clone() }, source).pixel(0, 0));
    (c.a > 0).then(|| opaque(c))
}

/// Une annotation seule, sauf un masque, un effet ou une zone recouverte, qui ont besoin de l'image.
pub fn draw_one(c: &Canvas, d: &Document, a: &Annotation, sampling: SamplingOptions) {
    draw_shadow(c, a);
    c.save();
    turn(c, a);
    let s = &a.style;
    match &a.kind {
        Kind::Stamp { stamp, from, to } => {
            stroke(c, Some(s.color), None, &upright(a));
            if let Some(glyph) = &sign(*stamp).1 { c.concat(&in_box(Rect::between(*from, *to))); stroke(c, None, Some(&Pen::new(readable(s.color), 2.0).rounded()), glyph); }
        }
        Kind::Arrow { .. } => draw_arrow(c, a, s.color, 0.0),
        Kind::Step { at, size } => {
            stroke(c, Some(s.color), None, &upright(a));
            let digits = text::layout(&d.number_of(a.id).to_string(), DEFAULT_FONT, size * 0.55, Boldness::SemiBold, false, TextAlign::Left);
            let fit = (size * 0.8 / digits.width).min(1.0); // trois chiffres tiennent encore dans la pastille
            c.translate(sk_point(*at - vec2(digits.width * fit / 2.0, digits.height * fit / 2.0)));
            c.scale((fit as f32, fit as f32));
            c.draw_path(&digits.ink, &solid(readable(s.color)));
        }
        Kind::Pointer { from, to, png } => if let Ok(image) = pointer_image(png) { draw_image(c, image.skia(), Rect::between(*from, *to), sampling); },
        Kind::Picture { from, to, mirrored, png, .. } => if let Ok(image) = picture_image(png) {
            let frame = Rect::between(*from, *to);
            if *mirrored { c.translate(((2.0 * frame.x + frame.width) as f32, 0.0)); c.scale((-1.0, 1.0)); }
            let intact = a.angle == 0.0 && (frame.width, frame.height) == (image.width() as f64, image.height() as f64); // pixels intacts
            draw_image(c, image.skia(), frame, if intact { sampling } else { smooth() });
        },
        Kind::Text { at, balloon, .. } => {
            let t = Note::of(a);
            if s.fill.is_some() || balloon.is_some() { stroke(c, s.fill, balloon.map(|_| Pen::new(s.color, t.border())).as_ref(), &t.outline); }
            c.draw_path(&t.ink.with_offset((at.x as f32, at.y as f32)), &solid(ink_of(s)));
        }
        Kind::Stroke { highlighter: true, .. } => stroke(c, None, Some(&Pen::new(s.color.with_alpha(round(s.color.a as f64 * 0.4) as u8), s.thickness).rounded()), &upright(a)), // un seul tracé : la teinte ne s'accumule pas aux croisements
        Kind::Stroke { .. } => stroke(c, None, Some(&Pen::new(s.color, s.thickness).rounded().dashed(s.dash)), &upright(a)),
        _ => stroke(c, s.fill, Some(&Pen::new(s.color, s.thickness).dashed(s.dash)), &upright(a)),
    }
    c.restore();
}

fn turn(c: &Canvas, a: &Annotation) { if let Some(m) = turn_of(a) { c.concat(&m); } }
fn turn_of(a: &Annotation) -> Option<Matrix> { (a.angle != 0.0).then(|| Matrix::rotate_deg_pivot(a.angle as f32, sk_point(editing::center(a)))) }

fn draw_shadow(c: &Canvas, a: &Annotation) {
    if !a.style.shadow || matches!(a.kind, Kind::Pointer { .. } | Kind::Picture { .. } | Kind::Stroke { highlighter: true, .. }) { return; }
    let near = if a.angle == 0.0 { bounds(&upright(a)) } else { outline_bounds(a) }.inflated(5.0 * a.style.thickness + 40.0, 5.0 * a.style.thickness + 40.0); // pointes comprises ; sans cadre, chaque ombre remplirait toute la vue
    for spread in [0.0, 2.0, 4.0, 6.0] { // de plus en plus large et toujours aussi pâle : un bord doux, sans calcul de flou
        c.save_layer_alpha(sk_rect(near), 23); // pour l'ensemble : pas plus foncé où le trait recouvre le fond
        c.translate((3.0, 3.0)); // dehors : l'ombre tombe du même côté quel que soit l'angle
        turn(c, a);
        silhouette(c, a, spread);
        c.restore();
    }
}

/// Forme noire de l'annotation, élargie. Un fond transparent ne fait pas d'ombre : elle le salirait.
fn silhouette(c: &Canvas, a: &Annotation, spread: f64) {
    let solid = a.style.fill.is_some_and(|f| f.a == 255);
    let (inside, black) = (solid.then_some(Color::BLACK), |width| Pen::new(Color::BLACK, width));
    match &a.kind {
        Kind::Arrow { .. } => draw_arrow(c, a, Color::BLACK, spread),
        Kind::Step { .. } | Kind::Stamp { .. } | Kind::Lens { .. } => stroke(c, Some(Color::BLACK), Some(&black(spread)), &upright(a)),
        Kind::Text { at, balloon, .. } => {
            let t = Note::of(a);
            if solid || balloon.is_some() { stroke(c, inside, Some(&black(balloon.map_or(0.0, |_| t.border()) + spread)), &t.outline); }
            if !solid { stroke(c, Some(Color::BLACK), Some(&black(spread / 2.0)), &t.ink.with_offset((at.x as f32, at.y as f32))); } // lettres fines : un bord plus serré
        }
        kind => stroke(c, inside, Some(&Pen { round: matches!(kind, Kind::Stroke { .. }), ..black(a.style.thickness + spread).dashed(a.style.dash) }), &upright(a)),
    }
}

fn draw_arrow(c: &Canvas, a: &Annotation, color: Color, spread: f64) {
    let Kind::Arrow { from, to, both, .. } = a.kind else { return };
    let edge = (spread > 0.0).then(|| Pen::new(color, spread));
    if a.style.dash == Dash::Solid || from == to { return stroke(c, Some(color), edge.as_ref(), &arrow(a, false)); }
    let (_, neck, back, _) = arrow_parts(from, to, both, a.style.thickness);
    let dotted = a.style.dash == Dash::Dotted;
    let (gap, shaft) = (if dotted { a.style.thickness * 1.5 } else { 0.0 }, (neck - back).length()); // centre du premier point : il ne touche pas la pointe
    // De la pointe vers l'arrière : un tiret coupé se voit moins au bout de la tige.
    if shaft > if both { 2.0 * gap } else { gap } {
        let end = if both { back + (neck - back) * (gap / shaft) } else { back };
        stroke(c, None, Some(&Pen { flat: !dotted, ..Pen::new(color, a.style.thickness + spread).dashed(a.style.dash) }), &line(neck + (back - neck) * (gap / shaft), end));
    }
    stroke(c, Some(color), edge.as_ref(), &arrow(a, true));
}

/// Illisible, ou plus grande que tout pointeur de Windows : refusée.
pub fn pointer_image(png: &Png) -> Result<&Bitmap> { png.image(POINTER_SIDE, POINTER_SIDE as u64 * POINTER_SIDE as u64) }
pub fn picture_image(png: &Png) -> Result<&Bitmap> { png.image(MAX_SIDE as u32, MAX_PIXELS as u64) }

/// Image d'origine dans le sens du document.
pub fn oriented(source: &Bitmap, of: &ImageRef) -> Bitmap {
    if of.turns == 0 && !of.mirrored && of.cuts.is_none() { return source.clone(); }
    let id = source.skia().unique_id();
    if let Some(known) = KEPT.with_borrow(|k| k.turned.iter().find(|t| t.source == id && (t.of.turns, t.of.mirrored, &t.of.cuts) == (of.turns, of.mirrored, &of.cuts)).map(|t| t.image.clone())) { return known; }
    let image = shortened(&turned(source, of.turns, of.mirrored), of.cuts.as_deref().unwrap_or_default());
    KEPT.with_borrow_mut(|k| {
        k.turned.retain(|t| t.source != id); // la dernière orientation montrée
        if k.turned.len() >= 4 { k.turned.remove(0); }
        k.turned.push(Turned { source: id, of: of.clone(), image: image.clone() });
    });
    image
}

fn rearranged(image: &Bitmap, width: usize, height: usize, from: impl Fn(usize, usize) -> usize + Sync) -> Bitmap {
    image.with_bytes(|old| {
        let mut new = vec![0u8; width * height * 4];
        effects::in_bands(&mut new, width * 4, 1, |first, band| for (i, p) in band.as_chunks_mut::<4>().0.iter_mut().enumerate() {
            let at = from(i % width, first + i / width) * 4;
            p.copy_from_slice(&old[at..at + 4]);
        });
        Bitmap::from_bytes(&new, width as i32, height as i32, image.is_opaque())
    })
}

/// Retourne, puis tourne vers la droite, sans perte.
pub fn turned(image: &Bitmap, turns: i32, mirrored: bool) -> Bitmap {
    if turns == 0 && !mirrored { return image.clone(); }
    let (w, h) = (image.width() as usize, image.height() as usize);
    let (width, height) = if turns % 2 == 1 { (h, w) } else { (w, h) };
    rearranged(image, width, height, |x, y| {
        let (x, y) = match turns { 0 => (x, y), 1 => (y, h - 1 - x), 2 => (w - 1 - x, h - 1 - y), _ => (w - 1 - y, x) };
        y * w + if mirrored { w - 1 - x } else { x }
    })
}

/// Sans les bandes retirées.
fn shortened(image: &Bitmap, cuts: &[Cut]) -> Bitmap {
    if cuts.is_empty() { return image.clone(); }
    let (mut xs, mut ys): (Vec<_>, Vec<_>) = ((0..image.width() as usize).collect(), (0..image.height() as usize).collect());
    for c in cuts { (if c.rows { &mut ys } else { &mut xs }).drain(c.at as usize..(c.at + c.size) as usize); }
    rearranged(image, xs.len(), ys.len(), |x, y| ys[y] * image.width() as usize + xs[x])
}

/// Couleur du texte : celle du style, sauf sur un fond plein de cette même couleur.
pub fn ink_of(s: &Style) -> Color { if s.fill == Some(s.color) { readable(s.color) } else { s.color } }

/// Noir ou blanc, selon le plus lisible sur ce fond : toujours 4,5:1 au moins (NFR-06).
pub fn readable(back: Color) -> Color {
    let linear = |c: u8| if c <= 10 { c as f64 / 255.0 / 12.92 } else { ((c as f64 / 255.0 + 0.055) / 1.055).powf(2.4) };
    if 0.2126 * linear(back.r) + 0.7152 * linear(back.g) + 0.0722 * linear(back.b) > 0.179 { Color::BLACK } else { Color::WHITE }
}

/// Texte d'une annotation, prêt à dessiner.
struct Note { ink: Path, size: f64, frame: Rect, outline: Path }
impl Note {
    fn of(a: &Annotation) -> Note {
        let Kind::Text { at, text, font, size, bold, italic, align, balloon } = &a.kind else { unreachable!("texte") };
        let t = text::layout(text, font, *size, if *bold { Boldness::Bold } else { Boldness::Normal }, *italic, *align);
        let (padding, frame) = (padding(*size, balloon.is_some()), Rect::new(at.x, at.y, t.width, t.height));
        let Some(b) = balloon else {
            let frame = frame.inflated(padding, padding);
            return Note { ink: t.ink.clone(), size: *size, frame, outline: rounded(frame, size / 6.0) };
        };
        let mut frame = frame.inflated(padding + (size - t.width).max(0.0) / 2.0, padding); // encore vide, elle a déjà une forme
        if b.oval { frame = frame.inflated(frame.width * 0.15, frame.height * 0.15); }
        Note { ink: t.ink.clone(), size: *size, frame, outline: bubble(frame, b) }
    }
    /// Contour d'une bulle : il suit la taille du texte.
    fn border(&self) -> f64 { round(self.size / 12.0).max(1.0) }
}
/// Marge du fond autour du texte.
pub fn padding(size: f64, balloon: bool) -> f64 { round(size / if balloon { 2.0 } else { 4.0 }) }
/// Cadre du texte et de son fond, sans la pointe d'une bulle.
pub fn box_of(text: &Annotation) -> Rect { Note::of(text).frame }

/// Cadre ou ovale, et sa pointe, d'un seul tenant.
fn bubble(frame: Rect, b: &Balloon) -> Path {
    let half = frame.width.min(frame.height) / 5.0; // demi-largeur de la pointe à sa base
    let body = if b.oval { ellipse(frame) } else { rounded(frame, half) };
    let center = frame.center();
    let within = |v: f64, low: f64, high: f64| v.max(low).min(high);
    let mut foot = pt(within(b.tail.x, frame.left() + 2.0 * half, frame.right() - 2.0 * half), within(b.tail.y, frame.top() + 2.0 * half, frame.bottom() - 2.0 * half));
    if b.oval { foot = center + (foot - center) * 0.6; }
    let along = b.tail - foot;
    if along.length() == 0.0 || frame.contains(b.tail) { return body; }
    let along = along.normalized();
    let side = vec2(-along.y, along.x) * half;
    path_op(&body, &polygon(&[foot + side, b.tail, foot - side]), PathOp::Union).unwrap_or(body)
}

// Sommets dans un cadre de 1 sur 1.
const TRIANGLE: &[Point] = &[pt(0.5, 0.0), pt(1.0, 1.0), pt(0.0, 1.0)];
const DIAMOND: &[Point] = &[pt(0.5, 0.0), pt(1.0, 0.5), pt(0.5, 1.0), pt(0.0, 0.5)];
const HEXAGON: &[Point] = &[pt(0.25, 0.0), pt(0.75, 0.0), pt(1.0, 0.5), pt(0.75, 1.0), pt(0.25, 1.0), pt(0.0, 0.5)];
static STAR: LazyLock<Vec<Point>> = LazyLock::new(|| {
    let points: Vec<Point> = (0..10).map(|i| { let (r, a) = (if i % 2 == 0 { 1.0 } else { 0.382 }, i as f64 * std::f64::consts::PI / 5.0); pt(r * a.sin(), -r * a.cos()) }).collect();
    let all = points.iter().fold(Rect::EMPTY, |r, p| r.with(*p));
    points.iter().map(|p| pt((p.x - all.x) / all.width, (p.y - all.y) / all.height)).collect()
});

/// Dans un carré de 16. Un corps, et un signe tracé par-dessus.
pub fn sign(kind: StampKind) -> (Path, Option<Path>) {
    const DISC: &str = "M8 0 A8 8 0 1 1 8 16 A8 8 0 1 1 8 0 Z";
    let path = |svg: &str| Path::from_svg(svg).expect("signe");
    match kind {
        StampKind::Check => (path(DISC), Some(path("M4.3 8.4 L7 11 L11.8 5.4"))),
        StampKind::Cross => (path(DISC), Some(path("M5.2 5.2 L10.8 10.8 M10.8 5.2 L5.2 10.8"))),
        StampKind::Warning => (path("M7 1.1 C7.5 0.3 8.5 0.3 9 1.1 L15.7 13.2 C16.2 14.1 15.7 15 14.7 15 H1.3 C0.3 15 -0.2 14.1 0.3 13.2 Z"), Some(path("M8 5.4 V9.4 M8 12.2 V12.21"))),
        StampKind::Question => (path(DISC), Some(path("M5.7 6.1 A2.35 2.35 0 1 1 9.1 8.2 C8.3 8.6 8 9 8 9.7 M8 12.3 V12.31"))),
        StampKind::Info => (path(DISC), Some(path("M8 7.4 V11.9 M8 4.2 V4.21"))),
        StampKind::Star => (polygon(&STAR.iter().map(|p| pt(p.x * 16.0, p.y * 16.0)).collect::<Vec<_>>()), None),
        StampKind::Heart => (path("M8 15 C2 10.6 0.4 7.6 0.4 5 C0.4 2.6 2.2 1 4.3 1 C5.9 1 7.3 1.9 8 3.3 C8.7 1.9 10.1 1 11.7 1 C13.8 1 15.6 2.6 15.6 5 C15.6 7.6 14 10.6 8 15 Z"), None),
        StampKind::Bolt => (path("M9.8 0 L2.5 9.2 H7.2 L6 16 L13.5 6.2 H8.8 Z"), None),
    }
}
fn in_box(r: Rect) -> Matrix { Matrix::scale_translate(((r.width / 16.0) as f32, (r.height / 16.0) as f32), (r.x as f32, r.y as f32)) }

/// Contour exact, tel qu'il est vu : pour viser, aligner, encadrer.
pub fn outline(a: &Annotation) -> Path { let p = upright(a); match turn_of(a) { Some(m) => p.with_transform(&m), None => p } }
/// Cadre de ce contour.
pub fn outline_bounds(a: &Annotation) -> Rect { bounds(&outline(a)) }

/// Contour avant rotation : le dessin la fait lui-même.
fn upright(a: &Annotation) -> Path {
    let scaled = |points: &[Point], r: Rect| polygon(&points.iter().map(|p| pt(r.x + p.x * r.width, r.y + p.y * r.height)).collect::<Vec<_>>());
    match &a.kind {
        Kind::Arrow { .. } => arrow(a, false),
        Kind::Shape { shape, from, to, .. } => {
            let r = Rect::between(*from, *to);
            match shape {
                ShapeKind::Line => line(*from, *to),
                ShapeKind::Rectangle => rectangle(r),
                ShapeKind::Ellipse => ellipse(r),
                ShapeKind::RoundedRectangle => rounded(r, r.width.min(r.height) / 6.0),
                ShapeKind::Triangle => scaled(TRIANGLE, r),
                ShapeKind::Diamond => scaled(DIAMOND, r),
                ShapeKind::Hexagon => scaled(HEXAGON, r),
                ShapeKind::Star => scaled(&STAR, r),
            }
        }
        Kind::Stamp { stamp, from, to } => { let mut b = PathBuilder::new_with_fill_type(PathFillType::Winding); b.add_path_with_transform(&sign(*stamp).0, &in_box(Rect::between(*from, *to)), None); b.detach() }
        Kind::Lens { from, to, .. } => ellipse(Rect::between(*from, *to)),
        Kind::Step { at, size } => { let half = vec2(size / 2.0, size / 2.0); ellipse(Rect::between(*at - half, *at + half)) }
        Kind::Text { .. } => Note::of(a).outline,
        Kind::Stroke { points, .. } => {
            let mut b = PathBuilder::new();
            b.move_to(sk_point(points[0]));
            for p in &points[if points.len() == 1 { 0 } else { 1 }..] { b.line_to(sk_point(*p)); } // un seul point : une pastille
            b.detach()
        }
        Kind::Pointer { from, to, .. } | Kind::Patch { from, to, .. } | Kind::Picture { from, to, .. } => rectangle(Rect::between(*from, *to)),
        Kind::Redaction { .. } | Kind::Effect { .. } => rectangle(pixel_box(a)),
    }
}

/// Tige et pointe d'un seul tenant : une couleur transparente garde la même teinte partout. `shaftless` : la pointe seule, la tige est en tirets.
fn arrow(a: &Annotation, shaftless: bool) -> Path {
    let Kind::Arrow { from, to, both, .. } = a.kind else { unreachable!("flèche") };
    if from == to { return Path::new(); }
    let (side, neck, back, head) = arrow_parts(from, to, both, a.style.thickness);
    let (wing, shaft) = (side * head / 2.0, side * (a.style.thickness / 2.0));
    let tail: &[Point] = if both { &[back + wing, from, back - wing] } else { &[] };
    if !shaftless { return polygon(&[&[to, neck + wing, neck + shaft, back + shaft], tail, &[back - shaft, neck - shaft, neck - wing]].concat()); }
    let mut b = PathBuilder::new_with_fill_type(PathFillType::EvenOdd);
    add_polygon(&mut b, &[to, neck + wing, neck - wing]);
    if both { add_polygon(&mut b, tail); }
    b.detach()
}
/// Direction en travers, les deux bouts de la tige, longueur d'une pointe.
fn arrow_parts(from: Point, to: Point, both: bool, thickness: f64) -> (Vector, Point, Point, f64) {
    let length = (to - from).length();
    let along = (to - from) / length;
    let head = (if both { length / 2.0 } else { length }).min(6.0 + 3.5 * thickness); // tout en pointe si elle est très courte
    (vec2(-along.y, along.x), to - along * head, if both { from + along * head } else { from }, head)
}

/// Ce point touche-t-il le trait, élargi de cette marge, ou l'intérieur ?
pub fn touches(a: &Annotation, at: Point, tolerance: f64) -> bool {
    if let Kind::Patch { from, to, png } = &a.kind { return Mask::of(png, MAX_SIDE, MAX_SIDE).is_ok_and(|m| m.covers(Rect::between(*from, *to), at)); } // ses trous laissent passer
    let (outline, p) = (outline(a), sk_point(at));
    let solid = !matches!(a.kind, Kind::Shape { .. } | Kind::Stroke { .. }); // déjà un contour plein
    let wide = pen::Pen { round: matches!(a.kind, Kind::Stroke { .. }), ..Pen::new(Color::BLACK, if solid { 0.0 } else { a.style.thickness } + 2.0 * tolerance) };
    wide.outline(&outline).contains(p) || (solid || a.style.fill.is_some()) && outline.contains(p)
}

/// Une image ajoutée illisible ne doit pas entrer dans un document.
pub fn check_picture(png: &Png) -> Result<(i32, i32)> { picture_image(png).map(|i| (i.width(), i.height())).map_err(|_| Fault::Damaged("Image illisible.")) }

