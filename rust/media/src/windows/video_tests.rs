//! REC-07, REC-08, REC-09 et REC-12 : vidéos dont chaque image porte son numéro, découpées puis relues.
//! Rien n'est affiché ni joué.
use super::{export, player, reader::{self, Pictures}, scaler::{Canvas, Scaler}, shared::*, file::{Shape, VideoFile}};
use crate::{player::Player, cut::{VideoCut, frames}, options::*, rules::{self, ExportError, GifSize, VideoInfo}, sound_track::RATE};
use crow_core::Guid;
use std::{cell::Cell, fs, io, path::{Path, PathBuf}, sync::atomic::{AtomicBool, Ordering::Relaxed}, thread, time::{Duration, Instant}};
use windows::Win32::Media::MediaFoundation::*;

const CELL: usize = 24;

struct Folder(PathBuf);
impl Folder {
    fn new() -> Folder { let f = std::env::temp_dir().join(format!("crow-video-{}", Guid::new())); fs::create_dir(&f).unwrap(); Folder(f) }
    fn at(&self, name: &str) -> PathBuf { self.0.join(name) }
    fn names(&self) -> Vec<String> { fs::read_dir(&self.0).unwrap().map(|e| e.unwrap().file_name().into_string().unwrap()).collect() }
}
impl Drop for Folder { fn drop(&mut self) { fs::remove_dir_all(&self.0).expect("fichier encore retenu"); } }

thread_local!(static BROKEN: Cell<bool> = const { Cell::new(false) });
/// Une carte graphique qui s'ouvre, puis refuse la suite.
pub fn fail(hardware: bool, next: i32) -> io::Result<()> { if hardware && next >= 2 && BROKEN.get() { Err(io::Error::other("carte")) } else { Ok(()) } }

struct Film { count: i32, fps: i32, width: i32, height: i32, sound: bool, /** Image non écrite : la précédente est prolongée. */ lost: i32, /** Des carrés qui changent à chaque image : de quoi occuper l'encodeur. */ busy: bool }
impl Default for Film { fn default() -> Self { Film { count: 400, fps: 30, width: 640, height: 360, sound: true, lost: -1, busy: false } } }

impl Film {
    /// Numéro en cases noires et blanches ; un bip de 10 ms toutes les dix images ; rouge en bas à gauche, gris foncé à droite.
    fn make(&self, path: &Path) -> VideoInfo {
        let (w, h) = (self.width as usize, self.height as usize);
        let mut dice = 1u32;
        let mut roll = |from: usize, to: usize| { dice = dice.wrapping_mul(1_664_525).wrapping_add(1_013_904_223); from + (dice >> 8) as usize % (to - from) };
        let _session = Session::new().unwrap();
        let gpu = Gpu::new().unwrap();
        let coding = VideoCoding { format: VideoFormat::H264, bits: crate::recording::bitrate(self.width, self.height, self.fps, crow_core::settings::VideoQuality::High), quality: None, sound_rate: 192 };
        let mut file = VideoFile::new(path, &gpu, &Shape { width: self.width, height: self.height, fps: self.fps, coding, sound: self.sound, fragmented: false }, false).unwrap();
        let easel = gpu.texture(self.width, self.height, windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_NV12, Use::Written).unwrap();
        for n in 0..self.count {
            let free = loop { match file.next() { Some(i) => break i, None => thread::sleep(Duration::from_millis(1)) } };
            gpu.lines(&easel, self.height * 3 / 2, true, |lines, pitch| {
                let mut fill = |from: usize, x: (usize, usize), y: (usize, usize), v: u8| for y in y.0..y.1 { lines[(from + y) * pitch..][x.0..x.1].fill(v); };
                fill(0, (0, w), (0, h / 2), 128);
                fill(0, (0, w), (h / 2, h), 63);
                fill(h, (0, w), (0, h / 2), 128);
                for b in 0..10 { fill(0, (b * CELL, (b + 1) * CELL), (0, CELL), if n >> b & 1 != 0 { 235 } else { 16 }); }
                if self.busy { for _ in 0..150 { let (x, y) = (roll(0, w - 32), roll(h / 4, h / 2 - 32)); fill(0, (x, x + roll(4, 32)), (y, y + roll(4, 32)), roll(16, 236) as u8); } }
                for y in h / 4..h / 2 { for p in lines[(h + y) * pitch..][..w / 4 * 2].as_chunks_mut::<2>().0 { *p = [102, 240]; } }
            }).unwrap();
            unsafe { gpu.context.CopyResource(&file.frame(free).texture, &easel); }
            if n != self.lost { file.write(free, n as i64, 1).unwrap(); }
            if !self.sound { continue; }
            let mut block = vec![0f32; RATE as usize / self.fps as usize * 2];
            if n % 10 == 0 { for (i, v) in block.iter_mut().take(RATE as usize / 100 * 2).enumerate() { *v = 0.8 * ((i / 2) as f32 * 0.4).sin(); } }
            file.write_sound(&block, n as i64 * RATE as i64 / self.fps as i64).unwrap();
        }
        file.finish().unwrap();
        reader::about(path).unwrap()
    }
}

/// Numéro et heure de chaque image. `scale` : taille par rapport à celles du film.
fn numbers(path: &Path, scale: f64) -> Vec<(i32, f64)> {
    let _session = Session::new().unwrap();
    let mut pictures = Pictures::open(&reader::about(path).unwrap(), None).unwrap();
    let mut found = vec![];
    while let Some((p, _)) = pictures.read().unwrap() {
        let at = |b: usize| (CELL as f64 / 2.0 * scale) as usize * p.pitch as usize + ((b * CELL + CELL / 2) as f64 * scale) as usize;
        let n = bytes(&p.sample, |y| (0..10).map(|b| ((y[at(b)] > 127) as i32) << b).sum()).unwrap();
        found.push((n, unsafe { p.sample.GetSampleTime() }.unwrap() as f64 / TICKS_PER_SECOND as f64));
    }
    found
}

/// Heure de chaque bip, et fin du son.
fn beeps(path: &Path) -> (Vec<f64>, f64) {
    let _session = Session::new().unwrap();
    let r = reader::open(path, reader::SOUND, None).unwrap();
    unsafe { r.SetCurrentMediaType(reader::SOUND, None, &kind(&MFMediaType_Audio, &MFAudioFormat_Float).unwrap()).unwrap(); }
    let (mut found, mut quiet, mut end) = (vec![], -1.0, 0.0);
    loop {
        let n = reader::next(&r, reader::SOUND).unwrap();
        if let Some(s) = &n.sample {
            let from = n.time as f64 / TICKS_PER_SECOND as f64;
            bytes(s, |b| for (i, v) in b.as_chunks::<8>().0.iter().enumerate() {
                let at = from + i as f64 / RATE as f64;
                end = at;
                if f32::from_le_bytes([v[0], v[1], v[2], v[3]]).abs() > 0.3 { if at - quiet > 0.05 { found.push(at); } quiet = at; }
            }).unwrap();
        }
        if n.ended { return (found, end); }
    }
}

fn mp4(hardware: bool) -> VideoExportOptions { VideoExportOptions { mode: RateMode::Bitrate, megabits: 3.0, encoder: if hardware { EncoderChoice::Auto } else { EncoderChoice::Software }, ..Default::default() } }
fn gif(size: GifSize, hardware: bool) -> VideoExportOptions { let (gif_width, gif_fps) = size.of(); VideoExportOptions { format: VideoFormat::Gif, gif_width, gif_fps, ..mp4(hardware) } }
fn to(video: &VideoInfo, cut: &VideoCut, path: &Path, options: &VideoExportOptions) -> Result<(), ExportError> { export::to(video, cut, path, options, &mut |_| {}, &AtomicBool::new(false)) }
fn kept(cut: &VideoCut) -> Vec<i32> { cut.kept().iter().flat_map(|r| r.from..r.to).collect() }

#[test]
fn cut_keeps_exactly_the_chosen_images_and_their_sound() {
    for (fps, width, height, hardware) in [(60, 640, 360, true), (30, 640, 360, false), (60, 1398, 502, true), (60, 1398, 502, false)] {
        let folder = Folder::new();
        let video = Film { fps, width, height, ..Default::default() }.make(&folder.at("original.mp4"));
        assert_eq!((video.width, video.height, video.fps, video.frames, video.has_sound), (width, height, fps, 400, true));
        let original = fs::read(&video.path).unwrap();
        let cut = VideoCut::new(400).move_start(37).move_end(351).remove(frames(133, 187)).remove(frames(200, 201));
        let (path, mut progress) = (folder.at("coupée.mp4"), 0.0);
        export::to(&video, &cut, &path, &mp4(hardware), &mut |p| { assert!(p >= progress); progress = p; }, &AtomicBool::new(false)).unwrap();
        assert_eq!(progress, 1.0);
        assert_eq!(original, fs::read(&video.path).unwrap());
        assert_eq!(folder.names().len(), 2);

        let (kept, seen) = (kept(&cut), numbers(&path, 1.0));
        assert_eq!(kept, seen.iter().map(|s| s.0).collect::<Vec<_>>());
        for (i, s) in seen.iter().enumerate() { assert!((i as f64 / fps as f64 - s.1).abs() < 0.001); }
        assert_eq!(reader::about(&path).unwrap().frames, kept.len() as i32);
        let expected: Vec<f64> = kept.iter().enumerate().filter(|k| k.1 % 10 == 0).map(|k| k.0 as f64 / fps as f64).collect();
        let (beeps, end) = beeps(&path);
        assert!((end - kept.len() as f64 / fps as f64).abs() < 0.025); // un bloc d'AAC dure 21 ms
        let worst = expected.iter().zip(&beeps).map(|(a, b)| (a - b).abs()).fold(0.0, f64::max);
        println!("{} images, {} bips, écart {:.2} ms", kept.len(), beeps.len(), worst * 1000.0);
        assert_eq!(expected.len(), beeps.len());
        assert!(worst < 0.002);
    }
}

/// Plus petite, moins rapide, dans chaque codec que cet ordinateur sait écrire : les bonnes images, à leur heure, avec leur son.
#[test]
fn every_codec_writes_the_asked_size_rate_and_sound() {
    let folder = Folder::new();
    let video = Film { fps: 60, width: 1280, height: 720, ..Default::default() }.make(&folder.at("original.mp4"));
    let cut = VideoCut::new(400).move_start(40).remove(frames(100, 160));
    for (format, codec) in [(VideoFormat::H264, MFVideoFormat_H264), (VideoFormat::Hevc, MFVideoFormat_HEVC), (VideoFormat::Av1, MFVideoFormat_AV1)] { for hardware in [true, false] {
        if !export::works(format, hardware) { println!("{format:?}, carte graphique {hardware} : pas d'encodeur ici"); continue; }
        for mode in [RateMode::Quality, RateMode::Bitrate, RateMode::Size] {
            let path = folder.at("a.mp4");
            to(&video, &cut, &path, &VideoExportOptions { format, mode, megabits: 3.0, megabytes: 2.0, height: Some(480), fps: Some(30), sound_rate: 128, encoder: if hardware { EncoderChoice::Hardware } else { EncoderChoice::Software }, ..Default::default() }).unwrap();
            println!("{format:?}, carte graphique {hardware}, {mode:?} : {} Ko", fs::metadata(&path).unwrap().len() / 1000);
            let w = reader::about(&path).unwrap();
            assert_eq!((w.width, w.height, w.fps, w.frames, w.has_sound), (854, 480, 30, 150, true));
            { let _session = Session::new().unwrap(); assert_eq!(codec, unsafe { reader::open(&path, reader::IMAGE, None).unwrap().GetNativeMediaType(reader::IMAGE, 0).unwrap().GetGUID(&MF_MT_SUBTYPE).unwrap() }); }
            let seen = numbers(&path, 480.0 / 720.0);
            assert_eq!(kept(&cut).into_iter().step_by(2).collect::<Vec<_>>(), seen.iter().map(|s| s.0).collect::<Vec<_>>());
            for (i, s) in seen.iter().enumerate() { assert!((i as f64 / 30.0 - s.1).abs() < 0.001); }
            assert!((beeps(&path).1 - 5.0).abs() < 0.025);
            fs::remove_file(&path).unwrap();
        }
    } }
}

/// Elle s'ouvre, écrit deux images, puis lâche : l'encodeur de Windows refait tout le fichier.
#[test]
fn a_card_that_gives_up_is_replaced_by_the_windows_encoder() {
    let folder = Folder::new();
    let video = Film { count: 60, ..Default::default() }.make(&folder.at("original.mp4"));
    let (cut, path) = (VideoCut::new(60).remove(frames(10, 20)), folder.at("a.mp4"));
    BROKEN.set(true);
    to(&video, &cut, &path, &mp4(true)).unwrap();
    assert_eq!(kept(&cut), numbers(&path, 1.0).iter().map(|s| s.0).collect::<Vec<_>>());
    assert!([4, 5].contains(&beeps(&path).0.len())); // le tout premier, au bord du fichier, se perd à chaque passage en AAC
    fs::remove_file(&path).unwrap();
    assert!(to(&video, &cut, &path, &VideoExportOptions { encoder: EncoderChoice::Hardware, ..mp4(true) }).is_err()); // exigée : ne pas la remplacer en silence
    BROKEN.set(false);
    assert_eq!(folder.names(), ["original.mp4"]);
}

#[test]
fn sound_alone_and_picture_alone() {
    let folder = Folder::new();
    let video = Film { count: 300, ..Default::default() }.make(&folder.at("original.mp4"));
    let (cut, sound, mute) = (VideoCut::new(300).move_start(25), folder.at("son.m4a"), folder.at("muette.mp4"));
    let mut progress = 0.0;
    export::to(&video, &cut, &sound, &VideoExportOptions { format: VideoFormat::Sound, sound_rate: 96, ..Default::default() }, &mut |p| progress = p, &AtomicBool::new(false)).unwrap();
    assert_eq!((progress, beeps(&sound).0.len()), (1.0, 27));
    assert!((90_000..125_000).contains(&fs::metadata(&sound).unwrap().len())); // 9,2 s à 96 kbit/s
    to(&video, &cut, &mute, &VideoExportOptions { sound: false, ..Default::default() }).unwrap();
    let written = reader::about(&mute).unwrap();
    assert_eq!((written.frames, written.has_sound), (275, false));
    to(&written, &VideoCut::new(275).move_end(40), &folder.at("encore.mp4"), &mp4(true)).unwrap(); // une source sans son, coupée à son tour
    assert_eq!(numbers(&folder.at("encore.mp4"), 1.0).iter().map(|s| s.0).collect::<Vec<_>>(), (25..65).collect::<Vec<_>>());
}

/// Largeur, hauteur, et pour chaque image ses pixels et sa durée.
type Seen = (usize, usize, Vec<(Vec<[u8; 4]>, i32)>);
fn decode(path: &Path) -> Seen {
    let mut codec = skia_safe::Codec::from_data(skia_safe::Data::new_copy(&fs::read(path).unwrap())).unwrap();
    let (w, h) = (codec.info().width(), codec.info().height());
    let info = crow_core::Bitmap::info(w, h, false);
    let all = (0..codec.get_frame_count()).map(|i| {
        let mut bytes = vec![0; info.compute_min_byte_size()];
        let options = skia_safe::codec::Options { zero_initialized: skia_safe::codec::ZeroInitialized::No, subset: None, frame_index: i, prior_frame: None, max_decode_memory: None };
        assert_eq!(skia_safe::codec::Result::Success, codec.get_pixels_with_options(&info, &mut bytes, info.min_row_bytes(), Some(&options)));
        (bytes.as_chunks::<4>().0.to_vec(), codec.get_frame_info(i).unwrap().duration / 10)
    }).collect();
    (w as usize, h as usize, all)
}
fn is_red(p: [u8; 4], by: u8) -> bool { p[2] > 255 - by && p[1] < by && p[0] < by }

/// Réduite par la carte graphique, l'image garde ses couleurs et sa moyenne.
#[test]
fn a_smaller_picture_keeps_its_colors() {
    let folder = Folder::new();
    let video = Film { count: 30, width: 1398, height: 502, sound: false, ..Default::default() }.make(&folder.at("original.mp4"));
    let (path, small) = (folder.at("a.gif"), folder.at("petite.mp4"));
    to(&video, &VideoCut::new(30), &small, &VideoExportOptions { width: Some(400), quality: 100, ..Default::default() }).unwrap();
    let written = reader::about(&small).unwrap();
    assert_eq!((written.width, written.height), (400, 144));
    to(&written, &VideoCut::new(30), &path, &VideoExportOptions { format: VideoFormat::Gif, gif_width: 400, gif_loop: false, ..Default::default() }).unwrap();
    assert!(!fs::read(&path).unwrap().windows(8).any(|w| w == b"NETSCAPE")); // une seule lecture
    let (w, _, all) = decode(&path);
    let (red, gray) = (all[0].0[110 * w + 60], all[0].0[50 * w + 300]);
    assert!(is_red(red, 18), "{red:?}");
    assert!(gray[0].abs_diff(130) < 6, "{gray:?}");
}

#[test]
fn size_is_foreseen_and_never_exceeded() {
    let folder = Folder::new();
    let video = Film { count: 450, width: 1280, height: 720, busy: true, ..Default::default() }.make(&folder.at("original.mp4"));
    let (cut, path, stop) = (VideoCut::new(450).remove(frames(150, 180)), folder.at("a.mp4"), AtomicBool::new(false));
    for (format, hardware) in [(VideoFormat::H264, true), (VideoFormat::H264, false), (VideoFormat::Hevc, true), (VideoFormat::Av1, true)] {
        if !export::works(format, hardware) { println!("{format:?}, carte graphique {hardware} : pas d'encodeur ici"); continue; }
        let base = VideoExportOptions { format, encoder: if hardware { EncoderChoice::Hardware } else { EncoderChoice::Software }, ..Default::default() };
        let weigh = |o: VideoExportOptions| -> Result<u64, ExportError> {
            let since = Instant::now();
            let (foreseen, took) = (export::estimate(&video, &cut, &o, &stop).unwrap(), since.elapsed());
            to(&video, &cut, &path, &o)?;
            let real = fs::metadata(&path).unwrap().len();
            fs::remove_file(&path).unwrap();
            println!("{format:?}, carte graphique {hardware}, {:?} {} : {} Ko, prévu {} en {took:.0?}, export {:.0?}", o.mode, match o.mode { RateMode::Quality => o.quality as f64, RateMode::Bitrate => o.megabits, RateMode::Size => o.megabytes }, real / 1000, foreseen / 1000, since.elapsed() - took);
            if o.mode != RateMode::Size { let r = foreseen as f64 / real as f64; assert!((0.85..1.15).contains(&r), "{r}"); }
            Ok(real)
        };
        let [low, middle, high] = [30, 60, 90].map(|quality| weigh(VideoExportOptions { quality, ..base }).unwrap() as f64);
        assert!(low * 1.1 < middle && middle * 1.1 < high);
        let asked = 14.0 * (1_000_000.0 + 192_000.0) / 8.0; // 14 secondes, son compris
        assert!((asked * 0.8..asked * 1.15).contains(&(weigh(VideoExportOptions { mode: RateMode::Bitrate, megabits: 1.0, ..base }).unwrap() as f64)));
        let small = VideoExportOptions { mode: RateMode::Size, megabytes: 1.0, ..base };
        match weigh(small) {
            Ok(real) => assert!(hardware && (600_000..=1_000_000).contains(&real)),
            // L'encodeur de Windows ne descend pas si bas pour cette image : mieux vaut le dire que d'écrire un fichier trop gros.
            Err(e) => {
                assert!(matches!(e, ExportError::TooLow), "{e:?}");
                assert_eq!(folder.names(), ["original.mp4"]);
                assert!(export::estimate(&video, &cut, &small, &stop).unwrap() > if hardware { 1_000_000 } else { 1_150_000 });
                assert!((1_200_000..=2_000_000).contains(&weigh(VideoExportOptions { megabytes: 2.0, ..small }).unwrap()));
            }
        }
    }
}

/// La fenêtre d'export essaie les encodeurs pendant qu'elle prévoit la taille : le pilote Intel faisait alors planter tout le programme.
#[test]
fn several_encoders_open_and_close_together() {
    for i in 0..4 { thread::scope(|s| {
        s.spawn(|| for f in [VideoFormat::H264, VideoFormat::Hevc, VideoFormat::Av1] { let _ = export::attempt(f, true); });
        s.spawn(move || { thread::sleep(Duration::from_millis(i * 60)); for f in [VideoFormat::Av1, VideoFormat::H264] { let _ = export::attempt(f, true); } });
    }); }
}

#[test]
fn size_of_a_long_gif_is_foreseen() {
    let folder = Folder::new();
    let video = Film { count: 600, sound: false, busy: true, ..Default::default() }.make(&folder.at("original.mp4"));
    let (path, o) = (folder.at("a.gif"), gif(GifSize::Small, true));
    let foreseen = export::estimate(&video, &VideoCut::new(600), &o, &AtomicBool::new(false)).unwrap();
    to(&video, &VideoCut::new(600), &path, &o).unwrap();
    let real = fs::metadata(&path).unwrap().len();
    println!("{} Ko, prévu {}", real / 1000, foreseen / 1000);
    assert!((0.85..1.15).contains(&(foreseen as f64 / real as f64)));
}

#[test]
fn a_lost_image_stays_replaced_by_the_one_before() {
    let folder = Folder::new();
    let video = Film { count: 100, sound: false, lost: 50, ..Default::default() }.make(&folder.at("original.mp4"));
    assert_eq!((video.frames, video.has_sound), (100, false));
    let path = folder.at("a.mp4");
    to(&video, &VideoCut::new(100).move_start(50).move_end(60), &path, &mp4(true)).unwrap();
    assert_eq!(numbers(&path, 1.0).iter().map(|n| n.0).collect::<Vec<_>>(), [49, 51, 52, 53, 54, 55, 56, 57, 58, 59]);
    assert_eq!(reader::about(&path).unwrap().frames, 10);
}

#[test]
fn cancelling_leaves_only_the_original() {
    let folder = Folder::new();
    let video = Film { count: 200, ..Default::default() }.make(&folder.at("original.mp4"));
    for (name, o) in [("a.mp4", mp4(true)), ("b.mp4", mp4(false)), ("a.gif", gif(GifSize::Small, true)), ("a.m4a", VideoExportOptions { format: VideoFormat::Sound, ..Default::default() })] {
        let stop = AtomicBool::new(false);
        let done = export::to(&video, &VideoCut::new(200), &folder.at(name), &o, &mut |p| if p > 0.3 { stop.store(true, Relaxed); }, &stop);
        assert!(matches!(&done, Err(ExportError::Failed(e)) if e.kind() == io::ErrorKind::Interrupted), "{done:?}");
        assert_eq!(folder.names(), ["original.mp4"]);
    }
}

#[test]
fn gif_shows_the_chosen_images_at_the_right_time() {
    let folder = Folder::new();
    let video = Film { count: 300, fps: 60, width: 960, height: 540, sound: false, ..Default::default() }.make(&folder.at("original.mp4"));
    let cut = VideoCut::new(300).move_start(30).remove(frames(90, 150));
    for (size, hardware) in [(GifSize::Small, true), (GifSize::Large, false)] {
        let path = folder.at("a.gif");
        to(&video, &cut, &path, &gif(size, hardware)).unwrap();
        let ((most, fps), kept, (w, h, all)) = (size.of(), kept(&cut), decode(&path));
        println!("{w} × {h}, {} images, {} Ko", all.len(), fs::metadata(&path).unwrap().len() / 1024);
        assert_eq!((w, h), (most.min(960) as usize, most.min(960) as usize * 9 / 16));
        assert_eq!(all.iter().map(|f| f.1).sum::<i32>(), kept.len() as i32 * 100 / 60);
        let (mut time, scale) = (0, w as f64 / 960.0);
        for (pixels, delay) in all {
            let at = |x: usize, y: usize| pixels[(y as f64 * scale) as usize * w + (x as f64 * scale) as usize];
            let number: i32 = (0..10).map(|b| ((at(b * CELL + CELL / 2, CELL / 2)[0] > 127) as i32) << b).sum();
            assert_eq!(kept[(time as f64 * fps as f64 / 100.0).round() as usize * 60 / fps as usize], number);
            assert!(is_red(at(200, 400), 12) && at(600, 200)[0].abs_diff(130) < 6, "{:?}, {:?}", at(200, 400), at(600, 200));
            time += delay;
        }
        fs::remove_file(&path).unwrap();
    }
}

fn held() -> u32 { let mut n = 0; unsafe { use windows::Win32::System::Threading::*; GetProcessHandleCount(GetCurrentProcess(), &mut n).unwrap(); } n }
/// Mémoire réservée par le programme, en Mo.
fn memory() -> usize {
    use windows::Win32::System::{ProcessStatus::*, Threading::GetCurrentProcess};
    let mut m = PROCESS_MEMORY_COUNTERS::default();
    unsafe { GetProcessMemoryInfo(GetCurrentProcess(), &mut m, size_of_val(&m) as u32).unwrap(); }
    m.PagefileUsage >> 20
}

/// La fenêtre d'export interrompt un calcul à chaque réglage changé : retenu, le décodeur coûterait 90 ressources et 160 Mo à chaque fois.
#[test]
fn an_interrupted_export_gives_everything_back() {
    let folder = Folder::new();
    let video = Film { count: 60, ..Default::default() }.make(&folder.at("original.mp4"));
    let interrupt = || { let stop = AtomicBool::new(false); assert!(export::to(&video, &VideoCut::new(60), &folder.at("a.gif"), &gif(GifSize::Small, true), &mut |p| if p > 0.3 { stop.store(true, Relaxed); }, &stop).is_err()); };
    interrupt();
    let before = (held(), memory());
    for _ in 0..10 { interrupt(); }
    thread::sleep(Duration::from_millis(300));
    println!("ressources : {} puis {} ; mémoire : {} Mo puis {}", before.0, held(), before.1, memory());
    assert!(held() < before.0 + 300); // les autres essais en ouvrent aussi
}

/// L'image que montre le lecteur, lue dans ses pixels.
struct Eye { player: Player, seen: i32, at: i32, images: i32, ended: bool }
impl Eye {
    fn new(video: &VideoInfo) -> Eye { Eye { player: player::Player::open(video.clone(), (4000, 4000), true, || {}), seen: -1, at: -1, images: 0, ended: false } }
    fn look(&mut self) {
        let news = self.player.take();
        assert!(!news.failed);
        if let Some(p) = news.picture {
            (self.seen, self.images) = ((0..10).map(|b| ((p.pixels[(CELL / 2 * p.width as usize + b * CELL + CELL / 2) * 4] > 127) as i32) << b).sum(), self.images + 1);
            assert_eq!(p.frame % 1024, self.seen); // dix cases
        }
        if let Some(at) = news.at { self.at = at; }
        self.ended |= news.ended;
    }
    fn wait(&mut self, ok: impl Fn(&Eye) -> bool) -> Duration {
        let since = Instant::now();
        loop { self.look(); if ok(self) || since.elapsed() > Duration::from_secs(5) { return since.elapsed(); } thread::sleep(Duration::from_millis(1)); }
    }
}

/// L'image montrée est bien celle du repère, à l'arrêt comme en lecture.
#[test]
fn player_shows_the_image_asked_for() {
    for fps in [60, 30] {
        let folder = Folder::new();
        let video = Film { fps, ..Default::default() }.make(&folder.at("original.mp4"));
        let mut eye = Eye::new(&video);
        println!("ouverture : {:.0?}", eye.wait(|e| e.seen == 0));
        for ask in [0, 1, 2, 3, 119, 120, 121, 250, 399, 398, 57, 56, 55, 0] {
            eye.player.show(ask);
            let took = eye.wait(|e| e.seen == ask);
            thread::sleep(Duration::from_millis(20));
            eye.look(); // aucune autre image ne vient après
            assert_eq!(ask, eye.seen);
            println!("{ask} : {took:.0?}");
        }
        for i in 0..200 { eye.player.show(i); } // glissé à la souris
        println!("après 200 demandes : {:.0?}", eye.wait(|e| e.seen == 199));
        assert_eq!(eye.seen, 199);
        eye.player.show(400); // la fin montre la dernière image
        eye.wait(|e| e.seen == 399);
        assert_eq!(eye.seen, 399);

        // La lecture suit l'heure, saute ce qui est retiré, et s'arrête au bout.
        let cut = VideoCut::new(400).remove(frames(100, 200)).move_end(220);
        eye.images = 0;
        let since = Instant::now();
        eye.player.play(&cut, 90);
        while !eye.ended && since.elapsed() < Duration::from_secs(5) { eye.look(); assert!(eye.at < 100 || eye.at >= 200 && eye.at < 220, "{}", eye.at); thread::sleep(Duration::from_millis(1)); }
        let (took, due) = (since.elapsed().as_secs_f64(), 30.0 / fps as f64);
        println!("30 images en {took:.2} s au lieu de {due:.2}, {} montrées", eye.images);
        assert!(eye.ended && eye.seen >= 218 && (due..due + 0.4).contains(&took));

        // Arrêtée en route, elle montre l'image du repère.
        for start in [200, 100, 3] { for step in [0, 1, -1, -start] {
            eye.player.play(&VideoCut::new(400), start);
            thread::sleep(Duration::from_millis(100));
            eye.look();
            let ask = (eye.at + step).max(0);
            eye.player.show(ask);
            eye.wait(|e| e.seen == ask);
            thread::sleep(Duration::from_millis(30)); // une image de la lecture, venue entre-temps, est corrigée
            eye.wait(|e| e.seen == ask);
            assert_eq!(ask, eye.seen);
        } }
        // Plus petite, sans changer d'image.
        eye.player.resize(320, 999);
        let since = Instant::now();
        let small = loop { if let Some(p) = eye.player.take().picture { break p; } assert!(since.elapsed() < Duration::from_secs(5)); };
        assert_eq!((small.width, small.height, small.pixels.len()), (320, 180, 320 * 180 * 4));
        drop(eye);
        fs::remove_file(&video.path).unwrap(); // le fichier est rendu aussitôt
    }
}

#[test]
fn a_damaged_video_is_refused_without_a_crash() {
    let folder = Folder::new();
    let (good, bad) = (folder.at("a.mp4"), folder.at("b.mp4"));
    let video = Film { count: 60, ..Default::default() }.make(&good);
    let mut bytes = fs::read(&good).unwrap();
    for (i, b) in bytes.iter_mut().enumerate().skip(2000).take(6000) { *b = (i * 7) as u8; }
    fs::write(&bad, &bytes).unwrap();
    let player = player::Player::open(VideoInfo { path: bad.clone(), ..video.clone() }, (640, 360), true, || {});
    for i in 0..60 { player.show(i); thread::sleep(Duration::from_millis(5)); }
    drop(player);
    let _ = to(&VideoInfo { path: bad.clone(), ..video }, &VideoCut::new(60), &folder.at("c.mp4"), &mp4(true));
    fs::write(&bad, [0; 5000]).unwrap();
    assert!(reader::about(&bad).is_err() && reader::about(&folder.at("absente.mp4")).is_err());
    fs::remove_file(&bad).unwrap();
}

/// Une demi-heure. Lancé à la main : une minute environ.
#[test]
#[ignore = "long"]
fn half_an_hour_takes_no_more_memory() {
    let folder = Folder::new();
    let video = Film { count: 30 * 60 * 5, fps: 5, width: 1280, height: 720, ..Default::default() }.make(&folder.at("original.mp4"));
    let before = memory();
    let mut eye = Eye::new(&video);
    println!("ouverture : {:.0?}", eye.wait(|e| e.images == 1));
    for ask in [8999, 4500, 0, 7000] { eye.player.show(ask); println!("image {ask} : {:.0?}, mémoire +{} Mo", eye.wait(|e| e.seen == ask % 1024), memory() - before); assert_eq!(eye.seen, ask % 1024); }
    drop(eye);
    println!("lecteur fermé : +{} Mo", memory().saturating_sub(before));
    let (mut most, since) = (0, Instant::now());
    export::to(&video, &VideoCut::new(9000).remove(frames(3000, 3100)), &folder.at("a.mp4"), &mp4(true), &mut |_| most = most.max(memory().saturating_sub(before)), &AtomicBool::new(false)).unwrap();
    println!("export : {:.0?}, +{most} Mo au plus, puis +{}", since.elapsed(), memory().saturating_sub(before));
    assert!(most < 600 && memory().saturating_sub(before) < 200);
}

/// Un film d'essai pour le Pilote, au chemin donné par `CROW_FILM`.
#[test]
#[ignore = "fabrique un fichier"]
fn makes_a_film_for_the_pilot() { Film { count: 300, width: 1280, height: 720, ..Default::default() }.make(Path::new(&std::env::var_os("CROW_FILM").expect("CROW_FILM"))); }

#[test]
fn the_screen_gets_the_right_colors() {
    let folder = Folder::new();
    let video = Film { count: 3, sound: false, ..Default::default() }.make(&folder.at("original.mp4"));
    let _session = Session::new().unwrap();
    let gpu = Gpu::new().unwrap();
    let mut easel = reader::Easel::new(&gpu, &video).unwrap();
    easel.take(&gpu, &Pictures::open(&video, None).unwrap().read().unwrap().unwrap().0).unwrap();
    let canvas = Canvas::new(&gpu, 320, 180, windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM).unwrap();
    let mut pixels = vec![];
    canvas.draw(&gpu, &Scaler::new(&gpu, &easel.whole).unwrap(), |_, line| pixels.extend_from_slice(line.as_chunks::<4>().0)).unwrap();
    assert!(is_red(pixels[120 * 320 + 60], 12), "{:?}", pixels[120 * 320 + 60]);
    let p = rules::bgra_from_nv12(128, 128, 128).to_le_bytes(); // la même règle que le calcul du processeur
    assert!(pixels[60 * 320 + 200].iter().zip(p).all(|(a, b)| a.abs_diff(b) <= 2), "{:?}, {p:?}", pixels[60 * 320 + 200]);
}
