//! Filmer sous Wayland : l'utilisateur choisit au bureau les écrans ou la fenêtre, et PipeWire en apporte les images (REC-01, CAP-12).
use super::{film::Filmed, is_wayland, portal::{self, DESKTOP, OBJECT, Options, Results, ask, failed, silent}, screens, surface::{lock, ratio, scaled}};
use crate::{app::app, overlay::selector::{ASKED, RecordTarget}, ui};
use crow_core::{Bitmap, PixelRect, Result, log, strings};
use crow_media::linux::{film::Scene, gst::Chain};
use skia_safe::{AlphaType, Canvas, ColorType, Data, FilterMode, ImageInfo, MipmapMode, Paint, Rect, SamplingOptions, canvas::SrcRectConstraint, images, surfaces};
use std::{io, os::fd::AsRawFd, sync::{Arc, Mutex, atomic::{AtomicBool, Ordering::Relaxed}}, time::{Duration, Instant}};
use zbus::{MatchRule, blocking::{Connection, MessageIterator}, message::Type, zvariant::{ObjectPath, OwnedFd}};

const SCREEN_CAST: &str = "org.freedesktop.portal.ScreenCast";
const SINKS: [&str; 8] = ["out0", "out1", "out2", "out3", "out4", "out5", "out6", "out7"]; // ponytail: huit écrans au plus
/// Une fenêtre réduite ou un écran immobile peut se taire, mais jamais avant sa première image.
const FIRST: Duration = Duration::from_secs(8);

/// Écrans ou fenêtre que le bureau donne à filmer, jusqu'à ce qu'il les reprenne.
pub(super) struct Cast { bus: Connection, file: OwnedFd, nodes: Vec<(u32, Option<PixelRect>)>, token: Option<String>, closed: Arc<AtomicBool> }
impl Drop for Cast { fn drop(&mut self) { let _ = self.bus.clone().close(); } } // le bureau ferme la session avec la connexion

/// Accord donné, et pas encore employé.
static GIVEN: Mutex<Option<Cast>> = Mutex::new(None);
pub(super) fn take() -> Option<Cast> { lock(&GIVEN).take() }

/// Demande au bureau ce qu'il faut filmer, et le garde pour `film::scene` ou `picture`. Faux si l'utilisateur refuse. Un accord gardé, `token`, ne sert que s'il montre toute la zone.
pub async fn agree(target: RecordTarget, pointer: bool) -> Result<bool> {
    if !is_wayland() { return Ok(true); }
    let window = target.window == ASKED;
    let token = app().settings.borrow().screen_cast_token.clone().filter(|_| !window);
    let open = |token: Option<String>| ui::job(move || Cast::open(window, pointer, token.as_deref()));
    let Some(mut cast) = open(token.clone()).await? else { return Ok(false) };
    if !window {
        let all: Vec<PixelRect> = screens::all().iter().map(|d| d.bounds).collect();
        let whole = |c: &Cast| shows(target.zone, &all, &c.places());
        if token.is_some() && !whole(&cast) { // il manque un écran à l'accord gardé
            drop(cast);
            let Some(again) = open(None).await? else { return Ok(false) };
            cast = again;
        }
        if !whole(&cast) { app().tell(strings::DESK_SCREEN_MISSING_TITLE, strings::DESK_SCREEN_MISSING); }
        if cast.token != token { let token = cast.token.clone(); app().change(|s| s.screen_cast_token = token); }
    }
    *lock(&GIVEN) = Some(cast);
    Ok(true)
}

/// Vrai si chaque écran que touche la zone est partagé : un écran oublié serait noir dans l'image.
fn shows(zone: PixelRect, screens: &[PixelRect], shared: &[Option<PixelRect>]) -> bool {
    let wanted: Vec<_> = screens.iter().map(|s| s.intersect(zone)).filter(|s| !s.is_empty()).collect();
    if shared.iter().any(Option::is_none) { return shared.len() >= wanted.len(); } // le bureau ne dit pas lesquels : seul leur nombre parle
    wanted.iter().all(|w| shared.iter().flatten().any(|s| s.contains(w.x + w.width / 2, w.y + w.height / 2))) // le milieu : un arrondi fait déborder l'écran voisin d'un pixel
}

impl Cast {
    /// `window` : une fenêtre, que le bureau fait choisir ; sinon, des écrans. `None` : l'utilisateur a refusé.
    fn open(window: bool, pointer: bool, token: Option<&str>) -> Result<Option<Cast>> {
        let bus = Connection::session().map_err(failed)?;
        let asked = Cast::ask(&bus, window, pointer, token);
        if !matches!(asked, Ok(Some(_))) { let _ = bus.close(); }
        asked
    }

    fn ask(bus: &Connection, window: bool, pointer: bool, token: Option<&str>) -> Result<Option<Cast>> {
        let ask = |member, options, session: Option<&ObjectPath<'static>>| match session {
            None => ask(bus, portal::PATIENCE, SCREEN_CAST, member, options, |o| (o,)),
            Some(s) if member == "Start" => ask(bus, portal::PATIENCE, SCREEN_CAST, member, options, |o| (s.clone(), "", o)),
            Some(s) => ask(bus, portal::PATIENCE, SCREEN_CAST, member, options, |o| (s.clone(), o)),
        };
        let name = format!("crow{}", crow_core::Guid::new().to_string().replace('-', ""));
        let Some(made) = ask("CreateSession", Options::from([("session_handle_token", name.into())]), None)? else { return Ok(None) };
        let session = made.get("session_handle").and_then(|s| s.downcast_ref::<&str>().ok()).and_then(|s| ObjectPath::try_from(s.to_owned()).ok()).ok_or_else(silent)?;

        let closed = Arc::new(AtomicBool::new(false));
        let rule = MatchRule::builder().msg_type(Type::Signal).sender(DESKTOP).and_then(|r| r.interface("org.freedesktop.portal.Session")).and_then(|r| r.member("Closed")).and_then(|r| r.path(session.clone())).map_err(failed)?.build();
        let (mut ends, over) = (MessageIterator::for_match_rule(rule, bus, None).map_err(failed)?, closed.clone());
        std::thread::spawn(move || if ends.next().is_some_and(|m| m.is_ok()) { over.store(true, Relaxed); }); // finit aussi avec la connexion

        let mut options = Options::from([("types", if window { 2u32 } else { 1 }.into()), ("multiple", (!window).into()), ("cursor_mode", if pointer { 2u32 } else { 1 }.into())]);
        if !window { options.insert("persist_mode", 2u32.into()); } // jusqu'à ce que l'utilisateur le retire
        if let Some(t) = token { options.insert("restore_token", t.to_owned().into()); }
        if ask("SelectSources", options, Some(&session))?.is_none() { return Ok(None); }
        let Some(started) = ask("Start", Options::new(), Some(&session))? else { return Ok(None) };

        let pair = |about: &Results, key| about.get(key).and_then(|v| <(i32, i32)>::try_from(v.try_clone().ok()?).ok());
        let nodes: Vec<(u32, Results)> = started.get("streams").and_then(|s| s.try_clone().ok()?.try_into().ok()).ok_or_else(silent)?;
        let nodes: Vec<_> = nodes.iter().take(SINKS.len()).map(|(node, about)| (*node, pair(about, "position").zip(pair(about, "size")).map(|((x, y), (w, h))| PixelRect::new(x, y, w, h)))).collect();
        if nodes.is_empty() { return Err(silent()); }
        let file = bus.call_method(Some(DESKTOP), OBJECT, Some(SCREEN_CAST), "OpenPipeWireRemote", &(&session, Options::new())).and_then(|m| m.body().deserialize::<OwnedFd>()).map_err(failed)?;
        let token = started.get("restore_token").and_then(|t| t.downcast_ref::<&str>().ok()).map(str::to_owned);
        Ok(Some(Cast { bus: bus.clone(), file, nodes, token, closed }))
    }

    /// Place de chacun dans l'image du bureau, si le bureau la dit.
    fn places(&self) -> Vec<Option<PixelRect>> { self.nodes.iter().map(|n| n.1.map(|p| scaled(p, ratio()))).collect() }
}

/// Les images d'un `Cast`. Le bureau n'en envoie que lorsque l'écran change : la dernière reste.
pub(super) struct Film { chain: Chain, last: Vec<Picture>, places: Vec<Option<PixelRect>>, zone: Option<PixelRect>, inside: PixelRect, gone: bool, cast: Cast, _filmed: Option<Filmed> }
#[derive(Default)]
struct Picture { bytes: Vec<u8>, width: i32, height: i32 }

impl Film {
    /// `zone` : en pixels de l'image du bureau ; `None` : toute la fenêtre choisie.
    pub fn new(cast: Cast, zone: Option<PixelRect>, filmed: Option<Filmed>) -> io::Result<Film> {
        let parts: Vec<String> = cast.nodes.iter().zip(SINKS).map(|((node, _), out)| format!("pipewiresrc fd={} path={node} do-timestamp=true ! videoconvert ! video/x-raw,format={{BGRx,BGRA}} ! appsink name={out} sync=false max-buffers=1 drop=true", cast.file.as_raw_fd())).collect();
        let chain = Chain::new(&parts.join("\n"))?.playing()?;
        let (places, last) = (cast.places(), cast.nodes.iter().map(|_| Picture::default()).collect());
        let mut film = Film { chain, last, places, zone, inside: PixelRect::default(), gone: false, cast, _filmed: filmed };
        let start = Instant::now();
        while film.last.iter().any(|p| p.width == 0) {
            film.take(20);
            if film.gone || start.elapsed() > FIRST { return Err(io::ErrorKind::TimedOut.into()); }
        }
        Ok(film)
    }

    fn take(&mut self, wait: u64) {
        if let Err(e) = self.chain.check() { log::error("Le bureau n'envoie plus d'image", &e); self.gone = true; }
        for (last, out) in self.last.iter_mut().zip(SINKS) {
            let Some(sample) = self.chain.pull(out, wait) else { self.gone |= self.chain.is_done(out); continue };
            let Some((width, height)) = sample.picture() else { continue }; // GNOME envoie parfois un bloc vide
            last.bytes.resize(width as usize * height as usize * 4, 0);
            (last.width, last.height) = (width, height);
            if sample.copy_picture(&mut last.bytes).is_ok() && self.zone.is_none() { self.inside = solid(&last.bytes, width, height); }
        }
        self.gone |= self.cast.closed.load(Relaxed);
    }

    /// Place de chaque image. Sans position, un écran seul est celui de la zone.
    fn screens(&self) -> impl Iterator<Item = PixelRect> { self.last.iter().zip(&self.places).map(|(p, place)| place.unwrap_or(PixelRect::new(0, 0, p.width, p.height))) }
}

/// GNOME donne une fenêtre dans un coin d'une image de la taille de l'écran, vide autour : seule la transparence dit où elle est. Son ombre n'en fait pas partie.
fn solid(bytes: &[u8], width: i32, height: i32) -> PixelRect {
    let (mut left, mut top, mut right, mut bottom) = (width, height, 0, 0);
    for (y, line) in (0..).zip(bytes.chunks_exact(width as usize * 4)) {
        let is_solid = |p: &[u8; 4]| p[3] >= 0x80;
        let line = line.as_chunks::<4>().0;
        let (Some(first), Some(last)) = (line.iter().position(is_solid), line.iter().rposition(is_solid)) else { continue };
        (left, right, top, bottom) = (left.min(first as i32), right.max(last as i32 + 1), top.min(y), y + 1);
    }
    if right == 0 { PixelRect::new(0, 0, width, height) } else { PixelRect::from_edges(left, top, right, bottom) } // image sans transparence
}

impl Scene for Film {
    fn content(&self) -> PixelRect {
        let Some(zone) = self.zone else { return PixelRect::new(0, 0, self.inside.width, self.inside.height) };
        if self.screens().any(|s| !s.intersect(zone).is_empty()) { zone } else { self.screens().reduce(|a, b| a.union(b)).unwrap_or(zone) }
    }
    fn scale(&self) -> f64 { ratio() }
    fn gone(&self) -> bool { self.gone }

    fn draw(&mut self, canvas: &Canvas, smooth: SamplingOptions) {
        let (content, from) = (self.content(), self.inside); // avant les nouvelles images : la taille donnée pour celle-ci
        self.take(0);
        let area = |r: PixelRect| Rect::from_xywh(r.x as f32, r.y as f32, r.width as f32, r.height as f32);
        for (p, at) in self.last.iter().zip(self.screens()) {
            let info = ImageInfo::new((p.width, p.height), ColorType::BGRA8888, AlphaType::Opaque, None);
            let Some(image) = images::raster_from_data(&info, unsafe { Data::new_bytes(&p.bytes) }, p.width as usize * 4) else { continue }; // dessinée avant que `p` ne change
            let (part, to, how) = if self.zone.is_none() { (from, PixelRect::new(0, 0, from.width, from.height), smooth) }
                else { (PixelRect::new(0, 0, p.width, p.height), PixelRect::new(at.x - content.x, at.y - content.y, at.width, at.height), if (at.width, at.height) == (p.width, p.height) { smooth } else { SamplingOptions::new(FilterMode::Linear, MipmapMode::Linear) }) };
            canvas.draw_image_rect_with_sampling_options(&image, Some((&area(part), SrcRectConstraint::Strict)), area(to), how, &Paint::default());
        }
    }
}

/// Écrans regardés pour une page qui défile.
static SEEN: Mutex<Option<Film>> = Mutex::new(None);
/// Cette zone telle qu'elle est maintenant, prise à l'accord donné.
pub(super) fn picture(zone: PixelRect) -> Result<Bitmap> {
    let mut seen = lock(&SEEN);
    if seen.is_none() { *seen = Some(Film::new(take().ok_or_else(silent)?, Some(zone), None)?); }
    let film = seen.as_mut().filter(|f| !f.gone).ok_or_else(silent)?;
    let content = film.content();
    let mut pixels = vec![0u32; content.width as usize * content.height as usize];
    let info = ImageInfo::new((content.width, content.height), ColorType::BGRA8888, AlphaType::Premul, None);
    film.draw(surfaces::wrap_pixels(&info, bytes_of(&mut pixels), content.width as usize * 4, None).ok_or_else(silent)?.canvas(), SamplingOptions::from(FilterMode::Linear));
    for p in &mut pixels { *p |= 0xFF000000; } // le quatrième octet du bureau ne veut rien dire
    Ok(Bitmap::from_pixels(&pixels, content.width))
}
fn bytes_of(pixels: &mut [u32]) -> &mut [u8] { unsafe { std::slice::from_raw_parts_mut(pixels.as_mut_ptr().cast(), size_of_val(pixels)) } }
/// Rend au bureau ce qu'il montrait.
pub fn forget() { drop(take()); drop(lock(&SEEN).take()); }

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_screen_in_the_zone_must_be_shared() {
        let (left, right, all) = (PixelRect::new(0, 0, 1920, 1080), PixelRect::new(1920, 0, 1280, 1024), PixelRect::new(0, 0, 3200, 1080));
        for (zone, shared, scale, expected) in [
            (all, vec![Some(left)], 1.0, false), // un seul écran coché : l'autre serait noir
            (all, vec![Some(right)], 1.0, false),
            (all, vec![Some(right), Some(left)], 1.0, true),
            (all, vec![Some(all)], 1.0, true), // tout le bureau d'un seul tenant
            (left, vec![Some(left)], 1.0, true),
            (left, vec![Some(right)], 1.0, false),
            (PixelRect::new(1900, 100, 40, 40), vec![Some(left)], 1.0, false), // à cheval
            (PixelRect::new(0, 0, 4800, 1620), vec![Some(left)], 1.5, false), // image plus grande que la place des fenêtres
            (PixelRect::new(0, 0, 4800, 1620), vec![Some(left), Some(right)], 1.5, true),
            (all, vec![Some(PixelRect { width: 1921, ..left })], 1.0, false), // un pixel de trop ne montre pas l'écran voisin
            (all, vec![None], 1.0, false), // places inconnues : le nombre seul
            (all, vec![None, None], 1.0, true),
            (left, vec![None], 1.0, true),
        ] {
            let places: Vec<_> = shared.iter().map(|p| p.map(|p| scaled(p, scale))).collect();
            assert_eq!(shows(zone, &[left, right].map(|s| scaled(s, scale)), &places), expected, "{zone:?} {shared:?}");
        }
    }

    #[test]
    fn a_window_is_found_in_the_empty_picture_around_it() {
        let mut pixels = vec![0x20000000u32; 100 * 60]; // son ombre
        for y in 5..45 { pixels[y * 100 + 10..][..70].fill(0xFF808080); }
        (pixels[5 * 100 + 10], pixels[44 * 100 + 79]) = (0, 0); // coins arrondis
        assert_eq!(solid(bytes_of(&mut pixels), 100, 60), PixelRect::new(10, 5, 70, 40));
        pixels.fill(0);
        assert_eq!(solid(bytes_of(&mut pixels), 100, 60), PixelRect::new(0, 0, 100, 60), "format sans transparence");
    }
}
