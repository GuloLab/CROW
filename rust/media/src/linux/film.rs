//! Filme dans un MP4, à cadence constante. Les images sont composées par le processeur : une copie de l'écran, puis la webcam et les marques.
use super::{file::{Pixels, Shape, VideoFile}, now, sound};
use crate::{
    TICKS_PER_SECOND, marks::{InputMarks, MarkPainter, Shortcut}, options::{EncoderChoice, VideoCoding, VideoFormat, WebcamLook},
    recording::{FIRST_IMAGES, Filmed, Place, Recorder, SOUND_DELAY, SoundInput, VideoQuality, bitrate, place_in, reduction, size_of}, sound_track::{Mixer, RATE, SoundState}, webcam::Webcam,
};
use crow_core::{PixelRect, log};
use skia_safe::{AlphaType, Canvas, Color, ColorType, Data, FilterMode, Image, ImageInfo, MipmapMode, Paint, PaintStyle, RRect, Rect, SamplingOptions, canvas::SrcRectConstraint, images, surfaces};
use std::{io, path::Path, sync::Arc, thread, time::{Duration, Instant}};

/// Ce qui est filmé : des écrans ou une fenêtre. Ne sert qu'au fil de la vidéo.
pub trait Scene {
    /// Place sur le bureau, en pixels ; change avec la fenêtre filmée.
    fn content(&self) -> PixelRect;
    /// Échelle de l'écran, pour la taille des marques.
    fn scale(&self) -> f64;
    /// Une image est arrivée.
    fn ready(&self) -> bool { true }
    /// Fenêtre fermée, ou écran débranché : il n'y a plus rien à filmer.
    fn gone(&self) -> bool;
    /// Dessine l'image de cet instant, le coin de `content` en 0, 0.
    fn draw(&mut self, canvas: &Canvas, smooth: SamplingOptions);
    /// Où est le pointeur sur le bureau ; lu une fois par image, avant les touches.
    fn pointer(&mut self) -> (i32, i32) { (0, 0) }
    /// Ce point montre ce qui est filmé, et non une fenêtre qui le recouvre, ni la barre de CROW ; puis : le clavier y va.
    fn aims(&mut self, _at: (i32, i32)) -> (bool, bool) { (false, false) }
    /// Cette touche ou ce bouton est enfoncé.
    fn key(&mut self, _key: u16) -> bool { false }
}

pub struct Request {
    /// Ouvre ce qui est filmé, sur le fil de la vidéo.
    pub open: Box<dyn FnOnce() -> io::Result<Box<dyn Scene>> + Send>,
    pub quality: VideoQuality,
    /// Chercher d'abord l'encodeur de la carte graphique.
    pub hardware: bool,
    /// Clics et raccourcis à dessiner ; `name` donne le nom d'un raccourci.
    pub marks: Option<InputMarks>,
    pub name: fn(Shortcut) -> String,
    /// Webcam à incruster.
    pub camera: Option<(Arc<Webcam>, WebcamLook)>,
    /// Sons à mélanger sur une seule piste ; vide pour une vidéo muette.
    pub sounds: Vec<SoundInput>,
    /// Sons fabriqués : rien n'est écouté.
    pub test: bool,
}

/// Images de retard rattrapées ; au-delà, la composition est trop lente pour cette taille, et la vidéo irait plus vite que la réalité.
const LATE: i64 = 4;
fn smooth() -> SamplingOptions { SamplingOptions::new(FilterMode::Linear, MipmapMode::Linear) }

/// À passer à `Recorder::run`, sur un fil à part.
pub fn film(recorder: &Arc<Recorder>, part: &Path, mut request: Request) -> io::Result<Filmed> {
    // D'abord : un micro met parfois une demi-seconde à s'ouvrir.
    let sounds: Vec<_> = request.sounds.iter().map(|s| SoundState::new(s.microphone)).collect();
    recorder.set_sounds(sounds.clone());
    let _listening: Vec<_> = request.sounds.iter().zip(&sounds).map(|(input, state)| sound::listen(input.clone(), state.clone(), recorder.clone(), request.test)).collect();
    let mut scene = (request.open)()?;
    let patience = Instant::now();
    while !(scene.ready() && sounds.iter().all(|s| s.ready())) && patience.elapsed() < FIRST_IMAGES && !recorder.is_stopping() { thread::sleep(Duration::from_millis(2)); }

    let (fps, content) = (recorder.fps(), scene.content());
    let (width, height) = size_of(content.width, content.height, fps);
    let coding = VideoCoding { format: VideoFormat::H264, bits: bitrate(width, height, fps, request.quality), quality: None, sound_rate: 192 };
    let file = VideoFile::open(part, &Shape { width, height, fps, coding, sound: !sounds.is_empty(), fragmented: true, pixels: Pixels::Bgrx }, if request.hardware { EncoderChoice::Auto } else { EncoderChoice::Software })?;
    recorder.set_hardware(file.hardware());
    let mut surface = surfaces::raster(&ImageInfo::new((width, height), ColorType::BGRA8888, AlphaType::Opaque, None), None, None).ok_or(io::ErrorKind::OutOfMemory)?;
    let mut face = request.camera.take().map(|(camera, look)| Face { camera, look, image: None, seen: 0 });
    let keep = |pixels: Vec<u32>, w: i32, h: i32| picture(&pixels.iter().flat_map(|p| p.to_le_bytes()).collect::<Vec<_>>(), w, h, AlphaType::Premul);
    let mut marks = request.marks.take().map(|m| (m, MarkPainter::new(keep, width, height, scene.scale() * reduction(content, width, height))));

    for s in &sounds { s.restart(); }
    recorder.clock().start(now());
    let (mut n, mut frames, mut dropped, mut mixer) = (0i64, 0u64, 0u64, Mixer::default());
    let mut shoot = || -> io::Result<()> {
        let mut resumed = true;
        loop {
            loop {
                while recorder.is_paused() && !recorder.is_stopping() && !scene.gone() { resumed = true; recorder.wait_stop(Duration::from_millis(10)); }
                thread::sleep(recorder.frame_due(n as u64)); // Linux se réveille à 0,1 ms près
                if !recorder.is_paused() || recorder.is_stopping() || scene.gone() { break; } // sinon : pause demandée pendant l'attente
            }
            if n > 0 && (recorder.is_stopping() || scene.gone()) { break; }
            mixer.write(&sounds, recorder.sound_due(), |mix, from| file.write_sound(mix, from))?;
            if !file.takes()? || recorder.elapsed() * fps as i64 / TICKS_PER_SECOND - n > LATE { (dropped, n) = (dropped + 1, n + 1); continue; }
            let content = scene.content();
            let whole = place_in(content, content, width, height);
            let scale = whole.width / content.width as f32;
            let canvas = surface.canvas();
            canvas.clear(Color::BLACK);
            canvas.save();
            canvas.clip_rect(area(whole), None, None);
            canvas.translate((whole.x, whole.y));
            canvas.scale((scale, scale));
            scene.draw(canvas, if scale == 1.0 { SamplingOptions::default() } else { smooth() });
            canvas.restore();
            if let Some(f) = &mut face { let at = place_in(content, f.look.place_in(content), width, height); f.draw(canvas, at); }
            if let Some((marks, painter)) = &mut marks {
                let at = n * TICKS_PER_SECOND / fps as i64;
                let place = scene.pointer();
                marks.follow(now(), place);
                let (inside, typing) = scene.aims(place);
                let pointer = inside.then(|| ((place.0 - content.x) as f64, (place.1 - content.y) as f64));
                marks.read(at, pointer, typing, resumed, |k| (scene.key(k), false));
                for (image, place, opacity) in painter.draw(marks, at, pointer, whole, scale as f64, request.name) {
                    let Some(image) = image else { continue };
                    let mut paint = Paint::default();
                    paint.set_alpha_f(opacity);
                    canvas.draw_image_rect_with_sampling_options(image, None, area(place), smooth(), &paint);
                }
            }
            resumed = false;
            let pixels = surface.peek_pixels().ok_or(io::ErrorKind::OutOfMemory)?;
            file.write(pixels.bytes().ok_or(io::ErrorKind::OutOfMemory)?, n, 1)?;
            (frames, n) = (frames + 1, n + 1);
        }
        if !sounds.is_empty() { thread::sleep(SOUND_DELAY); }
        mixer.write(&sounds, n * RATE as i64 / fps as i64, |mix, from| file.write_sound(mix, from)) // le son finit avec l'image
    };
    let shot = shoot();
    if let Err(e) = shot {
        if frames == 0 { return Err(e); }
        log::error("Vidéo interrompue, gardée jusque-là", &e); // disque plein
        recorder.cut(&e);
    }
    let finished = match file.finish() {
        Ok(()) => true,
        Err(e) if frames > 0 => { log::error("Fin de la vidéo", &e); recorder.cut(&e); false } // un MP4 fragmenté reste lisible
        Err(e) => return Err(e),
    };
    Ok(Filmed { frames, dropped, hardware: file.hardware(), finished })
}

fn area(p: Place) -> Rect { Rect::from_xywh(p.x, p.y, p.width, p.height) }

/// Image de 32 bits par pixel, sans marge.
pub fn picture(pixels: &[u8], width: i32, height: i32, alpha: AlphaType) -> Option<Image> {
    images::raster_from_data(&ImageInfo::new((width, height), ColorType::BGRA8888, alpha, None), Data::new_copy(pixels), width as usize * 4)
}

/// Webcam dans l'image de la vidéo, dans sa forme et bordée de clair.
struct Face { camera: Arc<Webcam>, look: WebcamLook, image: Option<Image>, seen: u64 }

impl Face {
    fn draw(&mut self, canvas: &Canvas, place: Place) {
        let image = &mut self.image;
        self.camera.read(&mut self.seen, |pixels, w, h| *image = if w == 0 { None } else { picture(pixels, w, h, AlphaType::Opaque) });
        let Some(image) = image else { return };
        let (w, h) = (image.width() as f32, image.height() as f32);
        let (x, y) = self.look.kept(image.width(), image.height());
        let (kept, radius, edge) = ((w * x as f32, h * y as f32), self.look.radius() as f32 * place.height, 0.014 * place.height);
        let shape = RRect::new_rect_xy(area(place), radius, radius);
        canvas.save();
        canvas.clip_rrect(shape, None, true);
        canvas.draw_image_rect_with_sampling_options(&*image, Some((&Rect::from_xywh((w - kept.0) / 2.0, (h - kept.1) / 2.0, kept.0, kept.1), SrcRectConstraint::Strict)), area(place), smooth(), &Paint::default());
        let mut line = Paint::default();
        line.set_color(Color::from_rgb(0xF6, 0xF7, 0xF9)).set_style(PaintStyle::Stroke).set_stroke_width(2.0 * edge).set_anti_alias(true); // la moitié du dehors est coupée
        canvas.draw_rrect(shape, &line);
        canvas.restore();
    }
}
