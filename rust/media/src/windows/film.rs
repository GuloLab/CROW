//! Filme une zone, un écran ou une fenêtre dans un MP4, à cadence constante (ARCH § 7).
use super::{Timer, compositor::{Compositor, Layer}, device::{self, Device, made}, fake, file::{Shape, VideoFile}, mf, now, priority, shared::Session, sound};
use crate::{
    lost::is_full, marks::{InputMarks, MarkPainter, Shortcut}, options::{EncoderChoice, VideoCoding, VideoFormat, WebcamLook},
    recording::{FIRST_IMAGES, Filmed, Recorder, SOUND_DELAY, SoundInput, VideoQuality, bitrate, place_in, reduction, size_of}, sound_track::{Mixer, RATE, SoundState}, webcam::Webcam,
};
use crow_core::{PixelRect, log};
use std::{collections::HashMap, io, path::Path, sync::{Arc, Mutex, PoisonError, atomic::{AtomicBool, Ordering::Relaxed}}, thread, time::{Duration, Instant}};
use windows::{
    Foundation::{TimeSpan, TypedEventHandler},
    Graphics::{Capture::*, DirectX::DirectXPixelFormat, SizeInt32},
    Win32::{Foundation::E_FAIL, Graphics::{Direct3D11::*, Dxgi::Common::*}, System::{Power::*, Threading::THREAD_PRIORITY_ABOVE_NORMAL}},
    core::*,
};

/// `hdr` : images en HDR, à convertir. `white` : blanc SDR, ou 0 si l'image est déjà en 8 bits.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Look { pub hdr: bool, pub white: f32 }

/// Un écran ou une fenêtre à filmer. `item` : rien pour un faux écran, dans les essais.
pub struct View { pub item: Option<GraphicsCaptureItem>, pub place: PixelRect, pub look: Look }

/// Souris et clavier à cet instant, pour les marques. Une fenêtre filmée ne montre que ce qui lui est destiné.
pub struct Input {
    /// En pixels du bureau.
    pub pointer: (i32, i32),
    /// Le pointeur est sur ce qui est filmé, et non sur une fenêtre absente des captures, comme la barre de CROW : arrêter la vidéo n'est pas un clic à montrer.
    pub inside: bool,
    /// Le clavier va à ce qui est filmé.
    pub typing: bool,
    /// Place sur le bureau du coin de ce qui est filmé.
    pub origin: (i32, i32),
}

/// Ce que le système dit de ce qui est filmé, relu pendant l'enregistrement.
pub trait Scene {
    /// Zone filmée, en pixels du bureau ; rien pour une fenêtre, filmée à la taille de son image.
    fn zone(&self) -> Option<PixelRect>;
    /// Échelle de l'écran, pour la taille des marques.
    fn scale(&self) -> f64 { 1.0 }
    /// Filmer le pointeur.
    fn has_pointer(&self) -> bool { true }
    /// La fenêtre seule, ou les écrans que touche la zone.
    fn views(&mut self) -> Result<Vec<View>>;
    /// Fenêtre fermée ou, demandé une fois par seconde (`second`), écran débranché ou modifié.
    fn is_gone(&mut self, second: bool) -> bool;
    /// Couleurs de la fenêtre : elle peut changer d'écran en cours de route.
    fn look(&mut self) -> Look { Look::default() }
    /// Dessins en direct posés sur la fenêtre filmée : poignée, et place dans la fenêtre. Sur un écran, ils sont déjà dans l'image.
    fn drawings(&mut self) -> Vec<(isize, PixelRect)> { vec![] }
    fn input(&mut self) -> Input;
    /// Cette touche ou ce bouton est enfoncé ; il l'a été depuis la dernière lecture.
    fn key(&mut self, key: u16) -> (bool, bool);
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

/// À passer à `Recorder::run`, sur un fil à part.
pub fn film(recorder: &Arc<Recorder>, part: &Path, request: Request) -> io::Result<Filmed> {
    let Request { open, quality, hardware, marks, name, camera, sounds, test } = request;
    priority(THREAD_PRIORITY_ABOVE_NORMAL);
    let _session = Session::new()?;
    // D'abord : un micro met parfois une demi-seconde à s'ouvrir.
    let _listening: Vec<_> = {
        let states: Vec<_> = sounds.iter().map(|s| SoundState::new(s.microphone)).collect();
        recorder.set_sounds(states.clone());
        sounds.into_iter().zip(states).map(|(input, state)| sound::listen(input, state, recorder.clone(), test)).collect()
    };
    let device = Device::new(D3D11_CREATE_DEVICE_VIDEO_SUPPORT).map_err(mf::io)?;
    let filmed = open().and_then(|mut scene| {
        let sources = sources(&device, &mut *scene, recorder.fps()).map_err(mf::io)?;
        let layer = camera.map(|(camera, look)| WebcamLayer::new(camera, look));
        let mut take = Take { recorder, device: &device, quality, hardware, marks, name, window: scene.zone().is_none(), scene, sources, drawings: HashMap::new(), layer };
        loop {
            match take.run(part) {
                // L'encodeur s'est ouvert, puis a refusé les premières images : tout reprendre avec celui de Windows coûte moins d'une seconde de vidéo.
                Err(Broken::First(code)) => {
                    log::info_numbers("Encodeur de la carte graphique en panne, repli logiciel", &[code as i64]);
                    take.hardware = false;
                }
                Err(Broken::Lost(e)) => return Err(e),
                Ok(filmed) => return Ok(filmed),
            }
        }
    });
    stay_awake(false);
    device.trim();
    filmed
}

/// Filmer sans toucher à rien ne laisse pas l'ordinateur s'endormir ni l'écran s'éteindre. Propre à ce fil : Windows l'oublie avec lui.
fn stay_awake(on: bool) { unsafe { SetThreadExecutionState(if on { ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED } else { ES_CONTINUOUS }) }; }

enum Broken { First(i32), Lost(io::Error) }

/// Images d'un clic ou d'un raccourci, gardées sur la carte graphique.
type Painter<'a> = MarkPainter<Option<ID3D11ShaderResourceView>, Box<dyn FnMut(Vec<u32>, i32, i32) -> Option<ID3D11ShaderResourceView> + 'a>>;

struct Take<'a> {
    recorder: &'a Arc<Recorder>,
    device: &'a Device,
    quality: VideoQuality,
    hardware: bool,
    marks: Option<InputMarks>,
    name: fn(Shortcut) -> String,
    window: bool,
    scene: Box<dyn Scene>,
    sources: Vec<Source>,
    drawings: HashMap<isize, Option<Source>>,
    layer: Option<WebcamLayer>,
}

fn sources(device: &Device, scene: &mut dyn Scene, fps: i32) -> Result<Vec<Source>> {
    let each = 600 * 10_000 / fps as i64; // au plus juste, une image sur six serait répétée (P-05)
    let (kind, pointer) = (if scene.zone().is_none() { Kind::Window } else { Kind::Screen }, scene.has_pointer());
    let all = scene.views()?.into_iter().map(|v| Source::new(device, v, each, kind, pointer)).collect::<Result<Vec<_>>>()?;
    if all.is_empty() { Err(E_FAIL.into()) } else { Ok(all) }
}

impl Take<'_> {
    /// Ce qui est filmé : la zone, ou la fenêtre à sa taille du moment.
    fn content(&self) -> PixelRect { self.scene.zone().unwrap_or_else(|| self.sources[0].place()) }

    fn run(&mut self, part: &Path) -> std::result::Result<Filmed, Broken> {
        let (recorder, device) = (self.recorder, self.device);
        let lost = |e: Error| Broken::Lost(mf::io(e));
        let (fps, sounds, content) = (recorder.fps(), recorder.sounds(), self.content());
        let (width, height) = size_of(content.width, content.height, fps);
        let coding = VideoCoding { format: VideoFormat::H264, bits: bitrate(width, height, fps, self.quality), quality: None, sound_rate: 192 };
        let shape = Shape { width, height, fps, coding, sound: !sounds.is_empty(), fragmented: true };
        let mut file = VideoFile::open(part, device, &shape, if self.hardware { EncoderChoice::Auto } else { EncoderChoice::Software }).map_err(Broken::Lost)?;
        recorder.set_hardware(file.hardware());
        let compositor = Compositor::new(device, width, height).map_err(lost)?;
        let mut painter: Option<Painter> = self.marks.is_some().then(|| {
            let keep = Box::new(|pixels: Vec<u32>, w: i32, h: i32| device.texture(w as u32, h as u32, DXGI_FORMAT_B8G8R8A8_UNORM, Some(&pixels)).and_then(|t| device.view(&t)).ok());
            MarkPainter::new(keep as _, width, height, self.scene.scale() * reduction(content, width, height))
        });
        let timer = Timer::new();

        let patience = Instant::now();
        while !(self.sources.iter().all(|s| s.image().is_some()) && sounds.iter().all(|s| s.ready())) && patience.elapsed() < FIRST_IMAGES && !recorder.is_stopping() { thread::sleep(Duration::from_millis(2)); }

        for s in &sounds { s.restart(); }
        recorder.clock().start(now());
        let (mut n, mut frames, mut dropped, mut mixer) = (0i64, 0u64, 0u64, Mixer::default());
        let mut shoot = || -> Result<()> {
            let mut resumed = true;
            loop {
                loop {
                    while recorder.is_paused() && !recorder.is_stopping() && !self.scene.is_gone(false) {
                        if !resumed { stay_awake(false); }
                        resumed = true;
                        recorder.wait_stop(Duration::from_millis(10));
                    }
                    timer.wait(recorder.frame_due(n as u64));
                    if !recorder.is_paused() || recorder.is_stopping() || self.scene.is_gone(false) { break; } // sinon : pause demandée pendant l'attente
                }
                let second = n % fps as i64 == 0;
                if n > 0 && (recorder.is_stopping() || self.scene.is_gone(second)) { break; }
                if self.window && second { let look = self.scene.look(); self.sources[0].look = look; }
                write_sound(&mut mixer, &sounds, &file, recorder.sound_due())?;
                if self.window { self.follow(); }
                let Some(free) = file.next() else { dropped += 1; n += 1; continue };
                self.compose(&compositor, file.frame(free), painter.as_mut(), n, (width, height), resumed);
                if resumed { stay_awake(true); }
                resumed = false;
                file.write(free, n, 1)?;
                (frames, n) = (frames + 1, n + 1);
            }
            if !sounds.is_empty() { thread::sleep(SOUND_DELAY); }
            write_sound(&mut mixer, &sounds, &file, n * RATE as i64 / fps as i64) // le son finit avec l'image
        };
        let shot = shoot().map_err(|e| (e.code().0, mf::io(e)));
        let cut = |what, code: i32, e: &io::Error| { log::info_numbers(what, &[code as i64]); recorder.cut(e); };
        if let Err((code, e)) = shot {
            if file.hardware() && n < fps as i64 && !is_full(&e) && unsafe { device.d3d.GetDeviceRemovedReason() }.is_ok() { return Err(Broken::First(code)); }
            if frames == 0 { return Err(Broken::Lost(e)); }
            cut("Vidéo interrompue, gardée jusque-là", code, &e); // carte graphique réinitialisée, disque plein
        }
        self.sources.clear();
        self.drawings.clear();
        let hardware = file.hardware();
        let finished = match file.finish() {
            Ok(()) => true,
            Err(e) if frames > 0 => { let code = e.code().0; cut("Fin de la vidéo", code, &mf::io(e)); false } // un MP4 fragmenté reste lisible (P-05)
            Err(e) => return Err(lost(e)),
        };
        Ok(Filmed { frames, dropped, hardware, finished })
    }

    fn compose(&mut self, compositor: &Compositor, to: &super::file::Frame, painter: Option<&mut Painter>, n: i64, (width, height): (i32, i32), resumed: bool) {
        let content = self.content();
        let images: Vec<_> = self.sources.iter().filter_map(|s| Some((s.image()?, place_in(content, s.place(), width, height), s.look.white))).collect();
        let views: Vec<Layer> = images.iter().map(|(i, p, w)| (i, *p, *w)).collect();
        let drawn: Vec<_> = self.drawings.values().flatten().filter_map(|s| Some((s.image()?, place_in(content, s.place(), width, height)))).collect();
        let mut marks: Vec<Layer> = drawn.iter().map(|(i, p)| (i, *p, 1.0)).collect();
        if let (Some(painter), Some(about)) = (painter, &mut self.marks) {
            let at = n * crate::TICKS_PER_SECOND / self.recorder.fps() as i64;
            let input = self.scene.input();
            about.follow(now(), input.pointer);
            let under = if self.window { self.sources.first() } else { self.sources.iter().find(|s| s.place().contains(input.pointer.0, input.pointer.1)) };
            let pointer = input.inside.then(|| {
                let (x, y) = about.pointer_at(under.map_or(i64::MAX, |s| s.taken()));
                (x - input.origin.0 as f64, y - input.origin.1 as f64)
            });
            about.read(at, pointer, input.typing, resumed, |k| self.scene.key(k));
            marks.extend(painter.draw(about, at, pointer, place_in(content, content, width, height), reduction(content, width, height), self.name).into_iter().filter_map(|(i, p, o)| Some((i.as_ref()?, p, o))));
        }
        let face = self.layer.as_mut().and_then(|l| { let (image, shape) = l.now(self.device)?; Some((image, place_in(content, l.look.place_in(content), width, height), shape)) });
        compositor.draw(Some(to), &views, face.as_ref().map(|(i, p, s)| (i, *p, *s)), &marks);
    }

    /// Ajoute les dessins ouverts depuis l'image précédente, retire ceux qui sont fermés.
    fn follow(&mut self) {
        let shown = self.scene.drawings();
        self.drawings.retain(|h, _| shown.iter().any(|s| s.0 == *h));
        for (handle, place) in shown {
            let source = self.drawings.entry(handle).or_insert_with(|| {
                // 8 bits même en HDR : rien n'y dépasse le blanc SDR (P-03).
                let opened = device::item(handle, true).and_then(|item| Source::new(self.device, View { item: Some(item), place, look: Look::default() }, 100_000, Kind::Drawing, false));
                opened.map_err(|e| log::error("Dessin absent de la vidéo", &e)).ok() // fermé entre-temps
            });
            if let Some(s) = source { s.lock().place = place; }
        }
    }
}

fn write_sound(mixer: &mut Mixer, sounds: &[Arc<SoundState>], file: &VideoFile, until: i64) -> Result<()> {
    let mut failure = Ok(());
    let _ = mixer.write(sounds, until, |mix, from| { failure = file.write_sound(mix, from); if failure.is_ok() { Ok(()) } else { Err(io::ErrorKind::Other.into()) } });
    failure
}

#[derive(Clone, Copy, PartialEq)]
enum Kind { Screen, Window, Drawing }

/// Un écran, la fenêtre, ou un dessin en direct : sa dernière image.
struct Source { kept: Arc<Mutex<Kept>>, look: Look, feed: Feed }

#[derive(Default)]
struct Kept { texture: Option<ID3D11Texture2D>, image: Option<ID3D11ShaderResourceView>, size: (u32, u32), place: PixelRect, taken: i64 }
unsafe impl Send for Kept {} // objets de Direct3D 11, comme `Device`

enum Feed { Screen(GraphicsCaptureSession, Direct3D11CaptureFramePool), Fake(Arc<AtomicBool>) }

impl Drop for Source {
    fn drop(&mut self) {
        match &self.feed {
            Feed::Screen(session, pool) => { let _ = (session.Close(), pool.Close()); }
            Feed::Fake(over) => over.store(true, Relaxed),
        }
    }
}

impl Source {
    fn lock(&self) -> std::sync::MutexGuard<'_, Kept> { self.kept.lock().unwrap_or_else(PoisonError::into_inner) }
    fn image(&self) -> Option<ID3D11ShaderResourceView> { self.lock().image.clone() }
    fn place(&self) -> PixelRect { self.lock().place }
    /// Instant de la dernière image, à l'horloge de `now`.
    fn taken(&self) -> i64 { self.lock().taken }

    /// `each` : au plus une image dans ce temps.
    fn new(device: &Device, View { item, place, look }: View, each: i64, kind: Kind, pointer: bool) -> Result<Source> {
        let kept = Arc::new(Mutex::new(Kept { place, ..Default::default() }));
        let Some(item) = item else { return Ok(Source { feed: Feed::Fake(pretend(device, kept.clone(), place)?), kept, look }) };
        let format = if look.hdr { DirectXPixelFormat::R16G16B16A16Float } else { DirectXPixelFormat::B8G8R8A8UIntNormalized };
        let size = item.Size()?;
        let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(&device.winrt, format, 2, size)?;
        let session = pool.CreateCaptureSession(&item)?;
        session.SetIsCursorCaptureEnabled(pointer && kind != Kind::Drawing)?; // la fenêtre filmée montre déjà le pointeur
        let _ = session.SetIsBorderRequired(kind == Kind::Window); // cadre dessiné par Windows : il suit la fenêtre et n'est pas dans l'image ; l'enlever est refusé avant Windows 11
        let _ = session.SetMinUpdateInterval(TimeSpan { duration: each });
        let (device, mine, size) = (device.clone(), kept.clone(), Mutex::new(size));
        pool.FrameArrived(&TypedEventHandler::new(move |pool: Ref<Direct3D11CaptureFramePool>, _| {
            let device = &device;
            let pool = pool.ok()?;
            let Ok(frame) = pool.TryGetNextFrame() else { return Ok(()) };
            let now = frame.ContentSize()?;
            keep(device, &mine, &frame, now, kind == Kind::Window)?;
            frame.Close()?;
            let mut size = size.lock().unwrap_or_else(PoisonError::into_inner);
            if kind != Kind::Window || now == *size || now.Width <= 0 || now.Height <= 0 { return Ok(()); }
            *size = now;
            pool.Recreate(&device.winrt, format, 2, now) // redimensionnée
        }))?;
        session.StartCapture()?;
        Ok(Source { kept, look, feed: Feed::Screen(session, pool) })
    }
}

fn keep(device: &Device, kept: &Mutex<Kept>, frame: &Direct3D11CaptureFrame, content: SizeInt32, window: bool) -> Result<()> {
    let from = device::texture(frame)?;
    let mut whole = D3D11_TEXTURE2D_DESC::default();
    unsafe { from.GetDesc(&mut whole) };
    // Après un changement de taille, la fenêtre ne remplit qu'une partie de l'image, ou la dépasse jusqu'à la suivante.
    let (width, height) = (whole.Width.min(content.Width.max(1) as u32), whole.Height.min(content.Height.max(1) as u32));
    let mut kept = kept.lock().unwrap_or_else(PoisonError::into_inner);
    kept.taken = frame.SystemRelativeTime()?.duration;
    if (width, height) != kept.size || kept.texture.is_none() {
        let texture = device.texture(width, height, whole.Format, None)?;
        (kept.image, kept.texture, kept.size) = (Some(device.view(&texture)?), Some(texture), (width, height));
        if window { kept.place = PixelRect::new(0, 0, width as i32, height as i32); }
    }
    let part = D3D11_BOX { left: 0, top: 0, front: 0, right: width, bottom: height, back: 1 };
    if let Some(texture) = &kept.texture { unsafe { device.context.CopySubresourceRegion(texture, 0, 0, 0, 0, &from, 0, Some(&part)) } }
    Ok(())
}

/// Faux écran des essais, sur son propre fil comme ceux de Windows.
fn pretend(device: &Device, kept: Arc<Mutex<Kept>>, place: PixelRect) -> Result<Arc<AtomicBool>> {
    let texture = device.texture(place.width as u32, place.height as u32, DXGI_FORMAT_B8G8R8A8_UNORM, None)?;
    let (image, target, screen, over) = (device.view(&texture)?, device.target(&texture, DXGI_FORMAT_B8G8R8A8_UNORM)?, fake::Screen::new(device)?, Arc::new(AtomicBool::new(false)));
    {
        let mut kept = kept.lock().unwrap_or_else(PoisonError::into_inner);
        kept.taken = screen.draw(&target, place.width, place.height, now());
        (kept.image, kept.texture) = (Some(image), Some(texture));
    }
    struct Moved<T>(T);
    unsafe impl<T> Send for Moved<T> {} // objets de Direct3D 11, comme `Device`
    let (stop, mine) = (over.clone(), Moved((target, screen)));
    thread::spawn(move || {
        let mine = &mine;
        let (target, screen) = &mine.0;
        let timer = Timer::new();
        while !stop.load(Relaxed) {
            fake::Screen::wait(&timer);
            let taken = screen.draw(target, place.width, place.height, now());
            kept.lock().unwrap_or_else(PoisonError::into_inner).taken = taken;
        }
    });
    Ok(over)
}

/// Image de la webcam sur la carte graphique.
pub(super) struct WebcamLayer { camera: Arc<Webcam>, look: WebcamLook, seen: u64, width: i32, height: i32, kept: Option<(ID3D11Texture2D, ID3D11ShaderResourceView)> }

impl WebcamLayer {
    pub fn new(camera: Arc<Webcam>, look: WebcamLook) -> WebcamLayer { WebcamLayer { camera, look, seen: 0, width: 0, height: 0, kept: None } }

    /// Image et forme, pour `Compositor` ; rien tant que la webcam ne donne rien.
    pub fn now(&mut self, device: &Device) -> Option<(ID3D11ShaderResourceView, [f32; 4])> {
        let (camera, mut seen) = (self.camera.clone(), self.seen);
        camera.read(&mut seen, |pixels, w, h| {
            if (w, h) != (self.width, self.height) {
                (self.width, self.height) = (w, h);
                self.kept = if w > 0 { several_sizes(device, w as u32, h as u32).ok() } else { None };
            }
            let Some((texture, image)) = &self.kept else { return };
            unsafe {
                device.context.UpdateSubresource(texture, 0, None, pixels.as_ptr().cast(), w as u32 * 4, 0);
                device.context.GenerateMips(image);
            }
        });
        self.seen = seen;
        let image = self.kept.as_ref()?.1.clone();
        let (x, y) = self.look.kept(self.width, self.height);
        Some((image, [self.look.aspect() as f32, x as f32, y as f32, self.look.radius() as f32]))
    }
}

/// Plusieurs tailles de la même image : réduite d'un coup, elle scintillerait.
fn several_sizes(device: &Device, width: u32, height: u32) -> Result<(ID3D11Texture2D, ID3D11ShaderResourceView)> {
    let about = D3D11_TEXTURE2D_DESC { Width: width, Height: height, MipLevels: 0, ArraySize: 1, Format: DXGI_FORMAT_B8G8R8A8_UNORM, SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 },
        BindFlags: (D3D11_BIND_RENDER_TARGET.0 | D3D11_BIND_SHADER_RESOURCE.0) as u32, MiscFlags: D3D11_RESOURCE_MISC_GENERATE_MIPS.0 as u32, ..Default::default() };
    let texture = made(|t| unsafe { device.d3d.CreateTexture2D(&about, None, Some(t)) })?;
    let image = device.view(&texture)?;
    Ok((texture, image))
}
