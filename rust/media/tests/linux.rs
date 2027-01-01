//! Vidéo sous Linux, avec GStreamer : chaque image fabriquée porte son numéro, chaque bip son heure. Ni écran, ni son, ni webcam.
#![cfg(target_os = "linux")]
mod common;
use common::Folder;
use crow_core::{PixelRect, settings::VideoQuality};
use crow_media::{cut::{VideoCut, frames}, linux::{self, export, file::{Files, Pixels, Shape, VideoFile}, film::{Request, Scene}, gst::Chain, player::Player, reader}, lost::{self, Outcome, VideoFiles}, marks::{InputMarks, key}, options::*, recording::*, rules::{ExportError, GifSize}, sound_track::RATE, webcam::WebcamLook};
use skia_safe::{AlphaType, Canvas, Codec, Color, ColorType, Data, ImageInfo, Paint, Rect, SamplingOptions, surfaces};
use std::{fs, io, path::{Path, PathBuf}, sync::{Arc, Mutex, atomic::{AtomicBool, Ordering::Relaxed}}, thread, time::{Duration, Instant}};

const CELL: i32 = 24;

/// Faux si cet ordinateur n'a pas de quoi filmer : l'essai ne dit alors rien.
fn able() -> bool {
    let missing = linux::gst::missing();
    if !missing.is_empty() { eprintln!("Manque : {missing}"); }
    missing.is_empty()
}

/// Numéro en cases noires et blanches, gris en haut, rouge en bas.
fn paint(canvas: &Canvas, n: i32, width: i32, height: i32) {
    canvas.clear(Color::from_rgb(130, 130, 130));
    let mut paint = Paint::default();
    let mut fill = |color, x: i32, y: i32, w: i32, h: i32| { paint.set_color(color); canvas.draw_rect(Rect::from_xywh(x as f32, y as f32, w as f32, h as f32), &paint); };
    fill(Color::RED, 0, height / 2, width, height);
    for b in 0..10 { fill(if n >> b & 1 != 0 { Color::WHITE } else { Color::BLACK }, b * CELL, 0, CELL, CELL); }
}

fn drawn(width: i32, height: i32, draw: impl FnOnce(&Canvas)) -> Vec<u8> {
    let mut surface = surfaces::raster(&ImageInfo::new((width, height), ColorType::BGRA8888, AlphaType::Opaque, None), None, None).unwrap();
    draw(surface.canvas());
    surface.peek_pixels().unwrap().bytes().unwrap().to_vec()
}

/// `shrunk` : de combien la vidéo est réduite. Le rouge des cases, en RGBA comme en BGRA, suffit à les lire.
fn number_in(pixels: &[u8], width: i32, shrunk: f64) -> i32 {
    let at = |v: f64| (v * CELL as f64 / shrunk) as usize;
    (0..10).filter(|b| pixels[(at(0.5) * width as usize + at(*b as f64 + 0.5)) * 4] > 127).map(|b| 1 << b).sum()
}

fn shape(width: i32, height: i32, fps: i32, sound: bool) -> Shape {
    Shape { width, height, fps, coding: VideoCoding { format: VideoFormat::H264, bits: bitrate(width, height, fps, VideoQuality::High), quality: None, sound_rate: 192 }, sound, fragmented: false, pixels: Pixels::Bgrx }
}

struct Film { count: i32, fps: i32, width: i32, height: i32, sound: bool, lost: i32, fragmented: bool }
impl Default for Film { fn default() -> Film { Film { count: 200, fps: 30, width: 640, height: 360, sound: true, lost: -1, fragmented: false } } }

impl Film {
    /// Un bip de 10 ms toutes les dix images, à partir de la sixième : les 21 premières millisecondes sont perdues. `lost` : image non écrite, la précédente est prolongée.
    fn write(&self, path: &Path) -> PathBuf {
        let file = VideoFile::open(path, &Shape { fragmented: self.fragmented, ..shape(self.width, self.height, self.fps, self.sound) }, EncoderChoice::Software).unwrap();
        for n in 0..self.count {
            while !file.takes().unwrap() { thread::sleep(Duration::from_millis(1)); }
            if n != self.lost { file.write(&drawn(self.width, self.height, |c| paint(c, n, self.width, self.height)), n as i64, 1).unwrap(); }
            if !self.sound { continue; }
            let mut block = vec![0.0; (RATE / self.fps * 2) as usize];
            if n % 10 == 5 { for (i, s) in block.iter_mut().take((RATE / 100 * 2) as usize).enumerate() { *s = 0.8 * ((i / 2) as f32 * 0.4).sin(); } }
            file.write_sound(&block, n as i64 * RATE as i64 / self.fps as i64).unwrap();
        }
        file.finish().unwrap();
        path.into()
    }
}

struct Seen { time: f64, width: i32, pixels: Vec<u8> }
impl Seen {
    fn number(&self) -> i32 { number_in(&self.pixels, self.width, 1.0) }
    fn at(&self, x: i32, y: i32) -> (i32, i32, i32) { let p = &self.pixels[((y * self.width + x) * 4) as usize..]; (p[2] as i32, p[1] as i32, p[0] as i32) }
}

fn chain(text: &str, path: &Path) -> Chain { Chain::new(text).unwrap().file("file", path).unwrap().playing().unwrap() }

fn images(path: &Path) -> Vec<Seen> {
    let chain = chain("filesrc name=file ! qtdemux name=d d.video_0 ! queue ! decodebin ! videoconvert ! video/x-raw,format=BGRx ! appsink name=out sync=false max-buffers=4", path);
    std::iter::from_fn(|| chain.next("out").unwrap()).map(|s| {
        let mut pixels = vec![0; s.len()];
        s.copy_to(&mut pixels).unwrap();
        Seen { time: s.time() as f64 / 1e9, width: s.size().0, pixels }
    }).collect()
}
fn numbers(path: &Path) -> Vec<i32> { images(path).iter().map(Seen::number).collect() }

fn beeps(path: &Path) -> Vec<f64> {
    let chain = chain("filesrc name=file ! qtdemux name=d d.audio_0 ! queue ! decodebin ! audioconvert ! audio/x-raw,format=F32LE,channels=2,layout=interleaved ! appsink name=out sync=false", path);
    let (mut found, mut quiet) = (vec![], -1.0);
    while let Some(s) = chain.next("out").unwrap() {
        for (i, pair) in s.floats().unwrap().as_chunks::<2>().0.iter().enumerate() {
            if pair[0].abs() <= 0.3 { continue; }
            let at = s.time() as f64 / 1e9 + i as f64 / RATE as f64;
            if at - quiet > 0.05 { found.push(at); }
            quiet = at;
        }
    }
    found
}
/// Ces bips sont à l'heure, à 3 ms près.
fn on_time(path: &Path, expected: &[f64]) {
    let heard = beeps(path);
    assert_eq!(expected.len(), heard.len());
    let worst = expected.iter().zip(&heard).map(|(a, b)| (a - b).abs()).fold(0.0, f64::max);
    assert!(worst < 0.003, "écart de {:.2} ms", worst * 1000.0);
}

fn kept(cut: &VideoCut) -> Vec<i32> { cut.kept().iter().flat_map(|r| r.from..r.to).collect() }
fn near(a: f64, b: f64, by: f64) { assert!((a - b).abs() <= by, "{a} au lieu de {b}"); }
fn seconds(ticks: i64) -> f64 { ticks as f64 / TICKS_PER_SECOND as f64 }
fn mp4() -> VideoExportOptions { VideoExportOptions { mode: RateMode::Bitrate, megabits: 3.0, encoder: EncoderChoice::Software, ..Default::default() } }
fn gif(size: GifSize) -> VideoExportOptions { let (gif_width, gif_fps) = size.of(); VideoExportOptions { format: VideoFormat::Gif, gif_width, gif_fps, ..Default::default() } }
fn save(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions) { export::to(video, cut, path, options, &mut |_| {}, &AtomicBool::new(false)).unwrap(); }

#[test]
fn a_chain_that_cannot_start_says_why() {
    if !able() { return; }
    let folder = Folder::new();
    assert!(Chain::new("filesrc name=file ! fakesink").unwrap().file("file", &folder.at("absent")).unwrap().play().is_err());
    assert_eq!(io::ErrorKind::Unsupported, Chain::new("absolument_rien ! fakesink").err().unwrap().kind());
}

#[test]
fn every_image_and_every_sound_is_in_its_place() {
    if !able() { return; }
    for (fps, width, height, fragmented) in [(60, 640, 360, false), (30, 640, 360, true), (60, 1398, 502, false)] {
        let folder = Folder::new();
        let path = Film { fps, width, height, fragmented, ..Default::default() }.write(&folder.at("a.mp4"));
        let video = reader::about(&path).unwrap();
        assert_eq!((width, height, fps, 200, true), (video.width, video.height, video.fps, video.frames, video.has_sound));
        let seen = images(&path);
        assert_eq!((0..200).collect::<Vec<_>>(), seen.iter().map(Seen::number).collect::<Vec<_>>());
        for (i, s) in seen.iter().enumerate() { near(s.time, i as f64 / fps as f64, 0.001); }
        let (red, gray) = (seen[100].at(width - 40, height - 40), seen[100].at(width - 40, 40));
        assert!(red.0 > 245 && red.1 < 12 && red.2 < 12, "rouge {red:?}");
        assert!((gray.2 - 130).abs() < 5, "gris {gray:?}");
        on_time(&path, &(0..20).map(|i| (i * 10 + 5) as f64 / fps as f64).collect::<Vec<_>>());
    }
}

#[test]
fn cut_keeps_exactly_the_chosen_images_and_their_sound() {
    if !able() { return; }
    for (fps, width, height) in [(60, 640, 360), (30, 1398, 502)] {
        let folder = Folder::new();
        let video = reader::about(&Film { count: 400, fps, width, height, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
        let (original, out) = (fs::read(&video.path).unwrap(), folder.at("coupée.mp4"));
        let cut = VideoCut::new(400).move_start(37).move_end(351).remove(frames(133, 187)).remove(frames(200, 201));
        let mut progress = 0.0;
        export::to(&video, &cut, &out, &mp4(), &mut |p| { assert!(p >= progress); progress = p; }, &AtomicBool::new(false)).unwrap();
        assert_eq!((1.0, 2), (progress, folder.names().len()));
        assert_eq!(original, fs::read(&video.path).unwrap());
        let (kept, seen) = (kept(&cut), images(&out));
        assert_eq!(kept, seen.iter().map(Seen::number).collect::<Vec<_>>());
        for (i, s) in seen.iter().enumerate() { near(s.time, i as f64 / fps as f64, 0.001); }
        let tracks = Files.measure(&out).unwrap();
        near(seconds(tracks[0].end), kept.len() as f64 / fps as f64, 0.001);
        near(seconds(tracks[1].end), kept.len() as f64 / fps as f64, 0.025); // un bloc d'AAC dure 21 ms
        on_time(&out, &kept.iter().enumerate().filter(|k| k.1 % 10 == 5).map(|k| k.0 as f64 / fps as f64).collect::<Vec<_>>());
    }
}

fn codec_of(path: &Path) -> Option<VideoFormat> {
    [(VideoFormat::H264, "h264parse"), (VideoFormat::Hevc, "h265parse"), (VideoFormat::Av1, "av1parse")].into_iter().find(|(_, parser)| {
        let chain = Chain::new(&format!("filesrc name=file ! qtdemux name=d d.video_0 ! {parser} ! appsink name=out sync=false max-buffers=1"));
        chain.and_then(|c| c.file("file", path)?.playing()?.next("out")).is_ok_and(|s| s.is_some())
    }).map(|f| f.0)
}

/// REC-12. Plus petite, moins rapide, dans chaque codec installé : les bonnes images, à leur heure, avec leur son.
#[test]
fn every_codec_writes_the_asked_size_rate_and_sound() {
    if !able() { return; }
    let folder = Folder::new();
    let video = reader::about(&Film { count: 400, fps: 60, width: 1280, height: 720, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
    let cut = VideoCut::new(400).move_start(40).remove(frames(100, 160));
    for format in [VideoFormat::H264, VideoFormat::Hevc, VideoFormat::Av1] {
        for hardware in [true, false] {
            if !export::works(format, hardware) { eprintln!("{format:?}, carte graphique {hardware} : pas d'encodeur ici"); continue; }
            for mode in [RateMode::Quality, RateMode::Bitrate, RateMode::Size] {
                let path = folder.at(&format!("{format:?}-{hardware}-{mode:?}.mp4"));
                save(&video, &cut, &path, &VideoExportOptions { format, mode, megabits: 3.0, megabytes: 2.0, height: Some(480), fps: Some(30), sound_rate: 128, encoder: if hardware { EncoderChoice::Hardware } else { EncoderChoice::Software }, ..Default::default() });
                let written = reader::about(&path).unwrap();
                assert_eq!((Some(format), 854, 480, 30, 150, true), (codec_of(&path), written.width, written.height, written.fps, written.frames, written.has_sound));
                let seen = images(&path);
                assert_eq!(kept(&cut).into_iter().step_by(2).collect::<Vec<_>>(), seen.iter().map(|s| number_in(&s.pixels, 854, 1.5)).collect::<Vec<_>>());
                for (i, s) in seen.iter().enumerate() { near(s.time, i as f64 / 30.0, 0.001); }
                near(seconds(Files.measure(&path).unwrap()[1].end), 5.0, 0.025);
            }
        }
    }
}

#[test]
fn sound_alone_and_picture_alone() {
    if !able() { return; }
    let folder = Folder::new();
    let video = reader::about(&Film { count: 300, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
    let cut = VideoCut::new(300).move_start(30);
    save(&video, &cut, &folder.at("son.m4a"), &VideoExportOptions { format: VideoFormat::Sound, sound_rate: 96, ..Default::default() });
    on_time(&folder.at("son.m4a"), &(0..27).map(|i| (i * 10 + 5) as f64 / 30.0).collect::<Vec<_>>());
    save(&video, &cut, &folder.at("muette.mp4"), &VideoExportOptions { sound: false, ..Default::default() });
    let mute = reader::about(&folder.at("muette.mp4")).unwrap();
    assert_eq!((270, false), (mute.frames, mute.has_sound));
}

/// Des carrés gris qui changent à chaque image : de quoi occuper l'encodeur.
fn busy(path: &Path, count: i32, width: i32, height: i32) -> VideoInfo {
    let file = VideoFile::open(path, &shape(width, height, 30, false), EncoderChoice::Software).unwrap();
    let mut dice = 1u64;
    let mut next = |most: i32| { dice = dice.wrapping_mul(6_364_136_223_846_793_005).wrapping_add(1_442_695_040_888_963_407); (dice >> 33) as i32 % most };
    for n in 0..count {
        while !file.takes().unwrap() { thread::sleep(Duration::from_millis(1)); }
        file.write(&drawn(width, height, |c| {
            paint(c, n, width, height);
            for _ in 0..150 {
                let gray = next(256) as u8;
                let mut ink = Paint::default();
                ink.set_color(Color::from_rgb(gray, gray, gray));
                c.draw_rect(Rect::from_xywh(next(width - 32) as f32, (height / 4 + next(height / 4 - 32)) as f32, (4 + next(28)) as f32, (4 + next(28)) as f32), &ink);
            }
        }), n as i64, 1).unwrap();
    }
    file.finish().unwrap();
    reader::about(path).unwrap()
}

#[test]
fn size_is_foreseen_and_never_exceeded() {
    if !able() { return; }
    let folder = Folder::new();
    let (video, cut) = (busy(&folder.at("original.mp4"), 450, 1280, 720), VideoCut::new(450).remove(frames(150, 180)));
    for format in [VideoFormat::H264, VideoFormat::Hevc, VideoFormat::Av1] {
        if !export::works(format, false) { continue; }
        let weigh = |o: VideoExportOptions| {
            let (o, path) = (VideoExportOptions { format, encoder: EncoderChoice::Software, ..o }, folder.at("a.mp4"));
            let foreseen = export::estimate(&video, &cut, &o, &AtomicBool::new(false)).unwrap() as f64;
            save(&video, &cut, &path, &o);
            let real = fs::metadata(&path).unwrap().len() as f64;
            fs::remove_file(&path).unwrap();
            if o.mode != RateMode::Size { assert!((0.85..1.15).contains(&(foreseen / real)), "{format:?} {:?} : prévu {foreseen}, réel {real}", o.mode); }
            real
        };
        let [low, middle, high] = [30, 60, 90].map(|quality| weigh(VideoExportOptions { quality, ..Default::default() }));
        assert!(low * 1.1 < middle && middle * 1.1 < high);
        let (asked, least) = (14.0 * (1_000_000.0 + 192_000.0) / 8.0, if format == VideoFormat::Av1 { 0.4 } else { 0.55 }); // x264 et surtout SVT-AV1 restent sous le débit demandé
        let real = weigh(VideoExportOptions { mode: RateMode::Bitrate, megabits: 1.0, ..Default::default() });
        assert!((asked * least..asked * 1.15).contains(&real), "{format:?} : {real} pour {asked}");
        let real = weigh(VideoExportOptions { mode: RateMode::Size, megabytes: 1.0, ..Default::default() });
        assert!((if format == VideoFormat::Av1 { 450_000.0 } else { 600_000.0 }..=1_000_000.0).contains(&real), "{format:?} : {real}");
    }
}

#[test]
fn a_lost_image_stays_replaced_by_the_one_before() {
    if !able() { return; }
    let folder = Folder::new();
    let video = reader::about(&Film { count: 100, sound: false, lost: 50, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
    assert_eq!((30, 100, false), (video.fps, video.frames, video.has_sound));
    save(&video, &VideoCut::new(100).move_start(50).move_end(60), &folder.at("coupée.mp4"), &mp4());
    assert_eq!(vec![49, 51, 52, 53, 54, 55, 56, 57, 58, 59], numbers(&folder.at("coupée.mp4")));
}

#[test]
fn gif_shows_the_chosen_images_at_the_right_time() {
    if !able() { return; }
    let folder = Folder::new();
    let video = reader::about(&Film { count: 300, fps: 60, width: 960, height: 540, sound: false, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
    let cut = VideoCut::new(300).move_start(30).remove(frames(90, 150));
    save(&video, &cut, &folder.at("a.gif"), &gif(GifSize::Normal));
    let mut codec = Codec::from_data(Data::new_copy(&fs::read(folder.at("a.gif")).unwrap())).unwrap();
    assert_eq!((800, 450), (codec.dimensions().width, codec.dimensions().height));
    let (kept, info, mut time) = (kept(&cut), ImageInfo::new((800, 450), ColorType::BGRA8888, AlphaType::Premul, None), 0);
    for i in 0..codec.get_frame_count() {
        let mut pixels = vec![0; 800 * 450 * 4];
        codec.get_pixels_with_options(&info, &mut pixels, 800 * 4, Some(&skia_safe::codec::Options { zero_initialized: skia_safe::codec::ZeroInitialized::No, subset: None, frame_index: i, prior_frame: None, max_decode_memory: None }));
        assert_eq!(kept[(time as f64 / 100.0).round() as usize * 6], number_in(&pixels, 800, 1.2));
        let red = &pixels[(400 * 800 + 600) * 4..][..3];
        assert!(red[2] > 240 && red[1] < 15 && red[0] < 15, "rouge {red:?}");
        time += codec.get_frame_info(i).unwrap().duration;
    }
    assert_eq!(kept.len() as i32 * 1000 / 60, time);
}

#[test]
fn cancelling_leaves_only_the_original() {
    if !able() { return; }
    let folder = Folder::new();
    let video = reader::about(&Film::default().write(&folder.at("original.mp4"))).unwrap();
    for (name, options) in [("a.mp4", mp4()), ("a.gif", gif(GifSize::Small))] {
        let stop = AtomicBool::new(false);
        let done = export::to(&video, &VideoCut::new(200), &folder.at(name), &options, &mut |p| if p > 0.3 { stop.store(true, Relaxed); }, &stop);
        assert!(matches!(done, Err(ExportError::Failed(e)) if e.kind() == io::ErrorKind::Interrupted));
        assert_eq!(vec!["original.mp4"], folder.names());
    }
}

/// REC-06. Processus tué : fin tronquée. Coupure de courant : fin remplie de zéros.
#[test]
fn a_real_video_cut_anywhere_is_recovered_up_to_there() {
    if !able() { return; }
    for sound in [false, true] {
        let folder = Folder::new();
        let whole = fs::read(Film { count: 300, sound, fragmented: true, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
        fs::remove_file(folder.at("original.mp4")).unwrap();
        for zeros in [0, 50_000, 3_000_000] {
            for at in [0.25, 0.5, 0.73, 0.9, 0.9999] {
                let mut bytes = whole[..(whole.len() as f64 * at) as usize].to_vec();
                bytes.resize(bytes.len() + zeros, 0);
                fs::write(folder.at("x.part.mp4"), bytes).unwrap();
                let done = lost::recover(&Files, &folder.at("x.part.mp4"));
                assert_eq!((Outcome::Recovered, vec!["x.mp4".to_string()]), (done.outcome, folder.names()), "{at}, {zeros} zéros, {:?}", done.error);
                let length = seconds(done.length);
                assert!((10.0 * at - 1.3..=10.0 * at + 0.8).contains(&length), "{length} s à {at}");
                if sound { near(length, seconds(Files.measure(&done.path).unwrap()[1].end), 0.6); }
                let count = Files.measure(&done.path).unwrap()[0].count as i32;
                assert_eq!((0..count).collect::<Vec<_>>(), numbers(&done.path)); // ni trou, ni image abîmée
                fs::remove_file(done.path).unwrap();
            }
        }
    }
}

#[test]
fn an_unreadable_or_empty_video_is_not_tried_again() {
    if !able() { return; }
    let folder = Folder::new();
    fs::write(folder.at("x.part.mp4"), (0..200_000).map(|i| (i * 7) as u8).collect::<Vec<_>>()).unwrap();
    assert_eq!(Outcome::Damaged, lost::recover(&Files, &folder.at("x.part.mp4")).outcome);
    assert_eq!(vec!["x_abîmée.mp4"], folder.names());
    fs::write(folder.at("y.part.mp4"), [0; 10]).unwrap();
    assert_eq!(Outcome::Empty, lost::recover(&Files, &folder.at("y.part.mp4")).outcome);
    assert_eq!(io::ErrorKind::InvalidData, reader::about(&folder.at("x_abîmée.mp4")).unwrap_err().kind());
}

/// Une vidéo encore filmée par un autre CROW n'est pas « réparée » sous ses pieds.
#[test]
fn a_video_being_filmed_is_left_alone() {
    if !able() { return; }
    let folder = Folder::new();
    let file = VideoFile::open(&folder.at("x.part.mp4"), &Shape { fragmented: true, ..shape(640, 360, 30, false) }, EncoderChoice::Software).unwrap();
    file.write(&drawn(640, 360, |c| paint(c, 0, 640, 360)), 0, 1).unwrap();
    assert_eq!(Outcome::Waiting, lost::recover(&Files, &folder.at("x.part.mp4")).outcome);
    file.finish().unwrap();
    assert_eq!(vec!["x.part.mp4"], folder.names());
}

/// L'image s'arrête quatre secondes avant le son : la copie finale ne doit pas s'attendre elle-même.
#[test]
fn a_short_picture_does_not_block_the_final_copy() {
    if !able() { return; }
    let folder = Folder::new();
    let (from, to) = (folder.at("a.part.mp4"), folder.at("b.mp4"));
    let file = VideoFile::open(&from, &Shape { fragmented: true, ..shape(640, 360, 30, true) }, EncoderChoice::Software).unwrap();
    for n in 0..30 { file.write(&[0; 640 * 360 * 4], n, 1).unwrap(); }
    for n in 0..50 { file.write_sound(&vec![0.0; (RATE / 10 * 2) as usize], n * RATE as i64 / 10).unwrap(); }
    file.finish().unwrap();
    Files.remux(&from, &to).unwrap();
    assert_eq!(30, Files.measure(&to).unwrap()[0].count);
}

#[test]
fn player_shows_the_image_asked_for_and_plays_only_what_is_kept() {
    if !able() { return; }
    for (fps, sound) in [(60, true), (30, false)] {
        let folder = Folder::new();
        let video = reader::about(&Film { count: 400, fps, sound, ..Default::default() }.write(&folder.at("original.mp4"))).unwrap();
        let player = Player::open(video, (640, 360), true, || {});
        let mut seen: Vec<i32> = vec![];
        let mut wait = |ok: &dyn Fn(i32, bool) -> bool| {
            let since = Instant::now();
            seen.clear();
            let mut ended = false;
            while since.elapsed() < Duration::from_secs(8) {
                let news = player.take();
                assert!(!news.failed);
                if let Some(p) = news.picture { assert_eq!((640, 360, p.frame), (p.width, p.height, number_in(&p.pixels, p.width, 1.0))); seen.push(p.frame); }
                ended |= news.ended;
                if ok(seen.last().copied().unwrap_or(-1), ended) { return (since.elapsed(), seen.clone()); }
                thread::sleep(Duration::from_millis(1));
            }
            panic!("rien ne vient : {seen:?}");
        };
        wait(&|f, _| f == 0);
        for ask in [1, 2, 3, 119, 120, 121, 250, 399, 398, 57, 56, 55, 0] { player.show(ask); wait(&|f, _| f == ask); }
        for i in 0..200 { player.show(i); } // glissé à la souris
        wait(&|f, _| f == 199);
        player.play(&VideoCut::new(400), 200);
        let (time, _) = wait(&|f, _| f >= 200 + fps);
        assert!((0.7..2.0).contains(&time.as_secs_f64()), "une seconde jouée en {time:?}");
        player.show(10);
        wait(&|f, _| f == 10);
        thread::sleep(Duration::from_millis(200));
        assert!(player.take().picture.is_none()); // à l'arrêt, rien ne bouge
        let cut = VideoCut::new(400).move_start(20).remove(frames(40, 300)).move_end(320);
        player.play(&cut, 30);
        let (time, all) = wait(&|_, ended| ended);
        assert!(all.iter().all(|f| (30..40).contains(f) || (300..320).contains(f)), "{all:?}");
        assert!(all.is_sorted() && all.last() == Some(&319), "{all:?}");
        assert!(time < Duration::from_secs_f64(30.0 / fps as f64 + 1.5), "{time:?}");
        player.resize(320, 320);
        let since = Instant::now();
        let small = loop { if let Some(p) = player.take().picture { break p; } assert!(since.elapsed() < Duration::from_secs(3)); thread::sleep(Duration::from_millis(1)); };
        assert_eq!((320, 180, 319), (small.width, small.height, small.frame));
    }
}

#[test]
fn history_shows_a_picture_and_the_length() {
    if !able() { return; }
    let folder = Folder::new();
    let path = Film { count: 45, height: 300, ..Default::default() }.write(&folder.at("a.mp4"));
    let (w, h, pixels) = reader::preview(&path, 400).unwrap();
    assert_eq!((400, 188, 400 * 188 * 4), (w, h, pixels.len()));
    fs::write(folder.at("abîmée.mp4"), [0; 5000]).unwrap();
    assert!(reader::preview(&folder.at("abîmée.mp4"), 400).is_err());
    assert!(reader::preview(&folder.at("absente.mp4"), 400).is_err());
}

/// Scène fabriquée : chaque image porte son rang.
struct Numbers { content: PixelRect, n: i32, slow: u64, gone: Arc<AtomicBool>, pointer: (i32, i32), down: Arc<Mutex<Vec<u16>>> }
impl Scene for Numbers {
    fn content(&self) -> PixelRect { self.content }
    fn scale(&self) -> f64 { 1.0 }
    fn gone(&self) -> bool { self.gone.load(Relaxed) }
    fn draw(&mut self, canvas: &Canvas, _: SamplingOptions) {
        paint(canvas, self.n, self.content.width, self.content.height);
        self.n += 1;
        thread::sleep(Duration::from_millis(self.slow));
    }
    fn pointer(&mut self) -> (i32, i32) { self.pointer }
    fn aims(&mut self, at: (i32, i32)) -> (bool, bool) { (self.content.contains(at.0, at.1), true) }
    fn key(&mut self, key: u16) -> bool { self.down.lock().unwrap().contains(&key) }
}

struct Stage { recorder: Arc<Recorder>, done: thread::JoinHandle<io::Result<Recording>>, gone: Arc<AtomicBool>, down: Arc<Mutex<Vec<u16>>> }

fn stage(path: PathBuf, fps: i32, content: PixelRect, slow: u64, change: impl FnOnce(&mut Request)) -> Stage {
    let (gone, down) = (Arc::new(AtomicBool::new(false)), Arc::new(Mutex::new(vec![])));
    let scene = Numbers { content, n: 0, slow, gone: gone.clone(), pointer: (300, 200), down: down.clone() };
    let mut request = Request { open: Box::new(move || Ok(Box::new(scene))), quality: VideoQuality::High, hardware: false, marks: None, name: |s| format!("{s:?}"), camera: None, sounds: vec![], test: false };
    change(&mut request);
    let recorder = Recorder::new(path, fps, linux::now, request.camera.as_ref().map(|c| c.0.clone()));
    let mine = recorder.clone();
    let done = thread::spawn(move || mine.run(&Files, |_, part| linux::film::film(&mine, part, request)));
    Stage { recorder, done, gone, down }
}
impl Stage {
    fn wait(&self, time: f64) { while seconds(self.recorder.elapsed()) < time { assert!(!self.done.is_finished()); thread::sleep(Duration::from_millis(1)); } }
    fn end(self) -> Recording { self.recorder.stop(); self.done.join().unwrap().unwrap() }
}

/// Un écran trop grand pour ce processeur : des images manquent, mais la vidéo dure ce qui a été filmé.
#[test]
fn a_slow_computer_loses_images_not_time() {
    if !able() { return; }
    let folder = Folder::new();
    let stage = stage(folder.at("a.mp4"), 60, PixelRect::new(0, 0, 640, 360), 40, |_| {});
    stage.wait(3.0);
    let video = stage.end();
    assert!((2.9..3.2).contains(&seconds(video.length)) && (60..160).contains(&video.dropped), "{video:?}");
    near(seconds(Files.measure(&video.path).unwrap()[0].end), 3.05, 0.15);
}

/// REC-01 et REC-03, sans écran : la durée, la cadence et la pause. Le son manque ici : la vidéo se fait, et le dit.
#[test]
fn filmed_time_is_right_and_pauses_are_cut_out() {
    if !able() { return; }
    let folder = Folder::new();
    let stage = stage(folder.at("a.mp4"), 60, PixelRect::new(100, 50, 640, 360), 0, |r| r.sounds = vec![SoundInput { microphone: false, device: Some("absent".into()) }]);
    stage.wait(1.0);
    assert!(stage.recorder.is_missing(false));
    stage.recorder.pause();
    thread::sleep(Duration::from_millis(700));
    stage.recorder.resume();
    stage.wait(2.0);
    let video = stage.end();
    assert_eq!((folder.at("a.mp4"), RecordingEnd::Normal, true, true, false), (video.path.clone(), video.end, video.ordinary, video.sound_lost, video.hardware));
    assert!((1.95..2.1).contains(&seconds(video.length)), "{video:?}");
    assert_eq!(vec!["a.mp4"], folder.names());
    let info = reader::about(&video.path).unwrap();
    assert_eq!((60, true), (info.fps, info.has_sound));
    near(info.frames as f64 / 60.0, seconds(video.length), 0.02);
    if video.dropped == 0 { assert_eq!((0..info.frames).collect::<Vec<_>>(), numbers(&video.path)); }
}

/// Le son fabriqué : un tic par seconde, présent dans la vidéo et espacé d'une seconde.
#[test]
fn heard_sound_is_in_the_video() {
    if !able() { return; }
    let folder = Folder::new();
    let stage = stage(folder.at("a.mp4"), 30, PixelRect::new(0, 0, 640, 360), 0, |r| (r.sounds, r.test) = (vec![SoundInput { microphone: true, device: None }], true));
    stage.wait(3.2);
    let video = stage.end();
    assert!(!video.sound_lost);
    let ticks = beeps(&video.path);
    assert!(ticks.len() >= 3 && ticks.windows(2).all(|w| (w[1] - w[0] - 1.0).abs() < 0.01), "{ticks:?}");
}

/// OVL-05 à OVL-07 : webcam fabriquée en bas à droite, halo et clic au pointeur, raccourci en bas.
#[test]
fn webcam_clicks_and_shortcuts_are_in_the_video() {
    if !able() { return; }
    let folder = Folder::new();
    let camera = linux::webcam::open(None, true);
    let (mut version, since) = (0, Instant::now());
    while !camera.read(&mut version, |_, _, _| {}) { assert!(since.elapsed() < Duration::from_secs(5)); thread::sleep(Duration::from_millis(10)); }
    let mine = camera.clone();
    let stage = stage(folder.at("a.mp4"), 30, PixelRect::new(100, 50, 640, 360), 0, move |r| (r.camera, r.marks, r.name) = (Some((mine, WebcamLook::default())), Some(InputMarks::new(true, true, false, None)), |_| "Ctrl + C".into()));
    stage.wait(0.3);
    *stage.down.lock().unwrap() = vec![key::CONTROL];
    thread::sleep(Duration::from_millis(100));
    *stage.down.lock().unwrap() = vec![key::CONTROL, key::A + 2, key::LBUTTON];
    thread::sleep(Duration::from_millis(500));
    let video = stage.end();
    assert!(camera.is_closed());
    let seen = images(&video.path);
    let last = seen.last().unwrap();
    if let Some(look) = std::env::var_os("CROW_LOOK") { fs::write(look, &last.pixels).unwrap(); }
    let place = WebcamLook::default().place_in(PixelRect::new(0, 0, 640, 360));
    let (face, corner, click, far) = (last.at(place.x + place.width / 2, place.y + place.height / 2), last.at(place.x + 2, place.y + 2), last.at(200, 150), last.at(60, 150));
    assert!(face.1 > 170 && face.0 < 40 && face.2 < 40, "webcam {face:?}");
    assert!(corner.0 > 200 && corner.1 < 60 || (110..150).contains(&corner.0), "coin {corner:?}"); // rond : le coin montre la vidéo
    assert!(click.0 > 180 && click.2 < 90, "clic {click:?}"); // ambre
    assert!((120..=140).contains(&far.0), "loin {far:?}");
    assert!((280..360).any(|x| { let p = last.at(x, 318); p.0 > 180 && p.1 > 180 && p.2 > 180 }), "raccourci absent");
}

#[test]
fn a_closed_window_ends_the_video() {
    if !able() { return; }
    let folder = Folder::new();
    let stage = stage(folder.at("a.mp4"), 30, PixelRect::new(0, 0, 320, 200), 0, |_| {});
    stage.wait(0.5);
    stage.gone.store(true, Relaxed);
    let video = stage.done.join().unwrap().unwrap();
    assert!((0.45..0.8).contains(&seconds(video.length)), "{video:?}");
}
