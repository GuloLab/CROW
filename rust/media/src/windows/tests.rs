//! Vidéos fabriquées sans filmer l'écran ni écouter le son, puis relues image par image.
use super::{compositor::Compositor, device::Device, file::{Shape, VideoFile, tests::BROKEN}, film::*, mf::{self, Files}};
use crate::{TICKS_PER_SECOND, lost::{VideoFiles, part_of}, marks::{InputMarks, key}, options::{EncoderChoice, VideoCoding, VideoFormat, WebcamLook}, recording::{Place, Recorder, Recording, RecordingEnd, SoundInput, VideoQuality, bitrate}, webcam::Webcam};
use crow_core::{PixelRect, hdr::HdrToSdr};
use std::{path::Path, sync::{Arc, Mutex, PoisonError}, thread, time::{Duration, Instant}};
use windows::Win32::Graphics::{Direct3D11::*, Dxgi::Common::*};

#[allow(dead_code)]
#[path = "../../tests/common/mod.rs"]
mod common;
#[allow(dead_code)]
#[path = "../../examples/mesure/reading.rs"]
mod reading;
use common::Folder;

const CELL: usize = 20;
const COLORS: [[f32; 3]; 7] = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0], [1.0, 1.0, 1.0], [0.0, 0.0, 0.0], [0.5, 0.5, 0.5], [1.0, 0.69, 0.0]];
const BGRA: DXGI_FORMAT = DXGI_FORMAT_B8G8R8A8_UNORM;

fn device() -> Device { Device::new(D3D11_CREATE_DEVICE_VIDEO_SUPPORT).unwrap() }
fn all(x: f32, width: i32, height: i32) -> Place { Place { x, y: 0.0, width: width as f32, height: height as f32 } }

/// Le numéro de l'image en cases noires et blanches sur la première ligne, des couleurs témoins en dessous.
fn picture(width: usize, height: usize, number: usize) -> Vec<u32> {
    let color = |c: [f32; 3]| c.iter().fold(0xFF, |p, v| p << 8 | (v * 255.0).round() as u32);
    (0..width * height).map(|i| match (i % width, i / width) {
        (x, y) if y < CELL && x < 8 * CELL => if number >> (x / CELL) & 1 != 0 { 0xFFFFFFFF } else { 0xFF000000 },
        (x, y) if (100..140).contains(&y) && x < 40 * COLORS.len() => color(COLORS[x / 40]),
        _ => 0xFF333333,
    }).collect()
}

fn film_pictures(path: &Path, hardware: bool, fps: i32, width: i32, height: i32, count: usize, skipped: fn(usize) -> bool) -> bool {
    let device = device();
    let coding = VideoCoding { format: VideoFormat::H264, bits: bitrate(width, height, fps, VideoQuality::Normal), quality: None, sound_rate: 192 };
    let mut file = VideoFile::open(path, &device, &Shape { width, height, fps, coding, sound: false, fragmented: true }, if hardware { EncoderChoice::Auto } else { EncoderChoice::Software }).unwrap();
    let used = file.hardware();
    let compositor = Compositor::new(&device, width, height).unwrap();
    for n in (0..count).filter(|n| !skipped(*n)) {
        let free = loop { if let Some(f) = file.next() { break f; } thread::sleep(Duration::from_millis(1)); };
        let image = device.view(&device.texture(width as u32, height as u32, BGRA, Some(&picture(width as usize, height as usize, n))).unwrap()).unwrap();
        compositor.draw(Some(file.frame(free)), &[(&image, all(0.0, width, height), 0.0)], None, &[]);
        file.write(free, n as i64, 1).unwrap();
    }
    file.finish().unwrap();
    used
}

#[test]
fn every_frame_is_in_its_place_with_its_colors() {
    for (hardware, fps, width, height) in [(true, 60, 1920, 1080), (false, 30, 1280, 720), (true, 30, 320, 240), (false, 60, 302, 198), (true, 60, 1398, 502)] {
        let folder = Folder::new();
        let (part, path) = (folder.at("essai.part.mp4"), folder.at("essai.mp4"));
        let used = film_pictures(&part, hardware, fps, width, height, 90, |_| false);
        println!("{width} × {height} à {fps} : encodeur de la carte graphique {used}");
        assert!(hardware || !used);
        Files.remux(&part, &path).unwrap();
        let track = Files.measure(&path).unwrap()[0];
        assert_eq!(90, track.count);
        assert!((90.0 / fps as f64 - track.end as f64 / 1e7).abs() < 0.001);
        let mut number = 0;
        reading::pictures(&path, |p| {
            assert_eq!(number, (0..8).filter(|b| p.at(b * CELL + CELL / 2, CELL / 2)[0] > 127).map(|b| 1 << b).sum::<usize>());
            assert!((number as f64 * 1e7 / fps as f64 - p.time as f64).abs() <= 10_000.0); // à 1 ms près
            if number == 45 {
                for (i, [r, g, b]) in COLORS.into_iter().enumerate() {
                    let luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                    let wanted = [16.0 + 219.0 * luma, 128.0 + 224.0 * (b - luma) / 1.8556, 128.0 + 224.0 * (r - luma) / 1.5748].map(|v| v.round() as i32);
                    let got = p.at(i * 40 + 20, 120).map(i32::from);
                    assert!(wanted.iter().zip(got).all(|(w, g)| (w - g).abs() <= 4), "{i} : attendu {wanted:?}, lu {got:?}");
                }
            }
            number += 1;
        }).unwrap();
        assert_eq!(90, number);
    }
}

/// Un ordinateur trop lent saute des images : les autres restent à leur heure.
#[test]
fn skipped_frames_do_not_shift_the_others() {
    let folder = Folder::new();
    let (part, path) = (folder.at("essai.part.mp4"), folder.at("essai.mp4"));
    film_pictures(&part, false, 30, 640, 360, 240, |n| n % 4 == 3);
    Files.remux(&part, &path).unwrap();
    let mut times = vec![];
    reading::pictures(&path, |p| times.push(p.time)).unwrap();
    let wanted: Vec<i64> = (0..240).filter(|n| n % 4 != 3).map(|n| n * TICKS_PER_SECOND / 30).collect();
    assert_eq!(wanted.len(), times.len());
    assert!(wanted.iter().zip(times).all(|(w, t)| (w - t).abs() <= 10_000)); // à 1 ms près
}

/// La plus grande taille que `size_of` laisse passer, à chaque cadence.
#[test]
fn the_largest_sizes_are_accepted_by_the_encoders() {
    for (hardware, fps) in [(true, 60), (true, 30), (false, 60), (false, 30)] {
        let (width, height) = crate::recording::size_of(5120, 2880, fps);
        let folder = Folder::new();
        film_pictures(&folder.at("essai.mp4"), hardware, fps, width, height, 8, |_| false);
        assert_eq!(8, Files.measure(&folder.at("essai.mp4")).unwrap()[0].count, "{width} × {height} à {fps}");
    }
}

/// Dernière image dessinée, en RVB.
fn read(device: &Device, compositor: &Compositor) -> impl Fn(i32, i32) -> u32 + use<> {
    unsafe {
        let mut about = D3D11_TEXTURE2D_DESC::default();
        compositor.canvas.GetDesc(&mut about);
        (about.Usage, about.BindFlags, about.CPUAccessFlags) = (D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ.0 as u32);
        let mut copy = None;
        device.d3d.CreateTexture2D(&about, None, Some(&mut copy)).unwrap();
        let copy = copy.unwrap();
        device.context.CopyResource(&copy, &compositor.canvas);
        let mut map = D3D11_MAPPED_SUBRESOURCE::default();
        device.context.Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut map)).unwrap();
        let all: Vec<Vec<u32>> = (0..about.Height).map(|y| std::slice::from_raw_parts((map.pData as *const u8).add((y * map.RowPitch) as usize) as *const u32, about.Width as usize).to_vec()).collect();
        device.context.Unmap(&copy, 0);
        move |x, y| all[y as usize][x as usize]
    }
}

fn row(device: &Device, image: &ID3D11Texture2D, width: i32, place: Place, white: f32) -> Vec<u32> {
    let compositor = Compositor::new(device, width, 1).unwrap();
    compositor.draw(None, &[(&device.view(image).unwrap(), place, white)], None, &[]);
    let at = read(device, &compositor);
    (0..width).map(|x| at(x, 0)).collect()
}

/// Suite pseudo-aléatoire, toujours la même.
fn random(mut seed: u32) -> impl FnMut() -> f64 {
    move || { seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223); (seed >> 8) as f64 / (1 << 24) as f64 }
}

/// Bits du demi-flottant ; nul sous 2^-14.
fn half(v: f32) -> u16 {
    let bits = v.to_bits();
    let size = (bits >> 13 & 0x3FFFF) as i32 - (112 << 10);
    (bits >> 16 & 0x8000) as u16 | size.max(0) as u16
}

/// Une vidéo et une image fixe du même écran HDR ont les mêmes couleurs.
#[test]
fn hdr_colors_match_still_images() {
    const N: usize = 4096;
    const WHITE: f32 = 3.2;
    let (device, mut next) = (device(), random(11));
    let pixels: Vec<u16> = (0..N * 4).map(|i| half(if i % 4 == 3 { 1.0 } else { (next() * if i < N { 14.0 } else { 3.2 } - 0.2) as f32 })).collect();
    let mut wanted = vec![0; N];
    HdrToSdr::new(WHITE).convert(&pixels, &mut wanted);
    let about = D3D11_TEXTURE2D_DESC { Width: N as u32, Height: 1, MipLevels: 1, ArraySize: 1, Format: DXGI_FORMAT_R16G16B16A16_FLOAT, SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 }, BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32, ..Default::default() };
    let data = D3D11_SUBRESOURCE_DATA { pSysMem: pixels.as_ptr().cast(), SysMemPitch: N as u32 * 8, SysMemSlicePitch: 0 };
    let mut image = None;
    unsafe { device.d3d.CreateTexture2D(&about, Some(&data), Some(&mut image)).unwrap() };
    let got = row(&device, &image.unwrap(), N as i32, all(0.0, N as i32, 1), WHITE);
    for (w, g) in wanted.iter().zip(got) { for shift in [0, 8, 16] { assert!(((w >> shift & 255) as i32 - (g >> shift & 255) as i32).abs() <= 1, "{w:08X} {g:08X}"); } }
}

#[test]
fn pixels_are_untouched_at_full_size_and_the_rest_is_black() {
    let (device, mut next) = (device(), random(5));
    let pixels: Vec<u32> = (0..64).map(|_| 0xFF000000 | (next() * (1 << 24) as f64) as u32).collect();
    let image = device.texture(64, 1, BGRA, Some(&pixels)).unwrap();
    assert_eq!(pixels[10..42], row(&device, &image, 32, all(-10.0, 64, 1), 0.0)); // zone à l'intérieur d'un écran
    assert_eq!([&[0xFF000000; 8][..], &pixels, &[0xFF000000; 8]].concat(), row(&device, &image, 80, all(8.0, 64, 1), 0.0)); // fenêtre rétrécie
}

#[test]
fn webcam_is_drawn_in_its_shape() {
    const W: i32 = 640;
    const H: i32 = 360;
    let device = device();
    let compositor = Compositor::new(&device, W, H).unwrap();
    let camera = Arc::new(Webcam::default());
    // Gauche et droite rouges, coupées par la forme ronde ; au centre, vert en haut et bleu en bas.
    camera.put(1280, 720, |to| for (i, p) in to.as_chunks_mut::<4>().0.iter_mut().enumerate() { *p = match (i % 1280, i / 1280) { (..270 | 1011.., _) => [0, 0, 255, 0], (_, ..360) => [0, 255, 0, 0], _ => [255, 0, 0, 0] }; });
    for round in [true, false] {
        let look = WebcamLook { round, ..Default::default() };
        let mut layer = WebcamLayer::new(camera.clone(), look);
        let r = look.place_in(PixelRect::new(0, 0, W, H));
        let (image, shape) = layer.now(&device).unwrap();
        compositor.draw(None, &[], Some((&image, Place { x: r.x as f32, y: r.y as f32, width: r.width as f32, height: r.height as f32 }, shape)), &[]);
        let at = { let at = read(&device, &compositor); move |x, y| at(x, y) & 0xFFFFFF };
        let (cx, cy) = (r.x + r.width / 2, r.y + r.height / 2);
        assert_eq!((0x00FF00, 0x0000FF), (at(cx, r.y + r.height / 4), at(cx, r.bottom() - r.height / 4)));
        assert_eq!(0, at(r.x + 1, r.y + 1)); // coin arrondi
        assert_eq!(if round { 0x00FF00 } else { 0xFF0000 }, at(r.x + 5, cy - 4));
        assert_eq!(0, at(r.x - 2, cy));
        assert!(at(cx, r.y) & 0xFF > 90, "{:06X}", at(cx, r.y)); // liseré clair
    }
    let mut layer = WebcamLayer::new(camera.clone(), WebcamLook::default());
    assert!(layer.now(&device).is_some());
    camera.clear(); // débranchée
    assert!(layer.now(&device).is_none());
    camera.put(64, 48, |_| {});
    assert!(layer.now(&device).is_some());
}

/// Deux faux écrans côte à côte, dont la zone ne prend qu'une partie. Le clic commence après la première image : enfoncé avant, il ne compterait pas.
struct Two(u32);
impl Scene for Two {
    fn zone(&self) -> Option<PixelRect> { Some(ZONE) }
    fn views(&mut self) -> windows::core::Result<Vec<View>> { Ok([0, 1280].map(|x| View { item: None, place: PixelRect::new(x, 0, 1280, 720), look: Look::default() }).into()) }
    fn is_gone(&mut self, _: bool) -> bool { false }
    fn input(&mut self) -> Input { self.0 += 1; Input { pointer: (800, 300), inside: true, typing: true, origin: (ZONE.x, ZONE.y) } }
    fn key(&mut self, k: u16) -> (bool, bool) { (self.0 > 5 && k == key::LBUTTON, false) }
}
const ZONE: PixelRect = PixelRect::new(0, 0, 1600, 720);

fn request(hardware: bool) -> Request {
    Request { open: Box::new(|| Ok(Box::new(Two(0)))), quality: VideoQuality::Normal, hardware, marks: None, name: |_| String::new(), camera: None,
        sounds: vec![SoundInput { microphone: false, device: None }, SoundInput { microphone: true, device: None }], test: true }
}

/// Filme pendant `during`, qui commence à la première image. Un essai à la fois : ils filment en temps réel.
fn record(folder: &Folder, request: Request, during: impl FnOnce(&Recorder) + Send) -> Recording {
    static ALONE: Mutex<()> = Mutex::new(());
    let _alone = ALONE.lock().unwrap_or_else(PoisonError::into_inner);
    let recorder = Recorder::new(folder.at("a.mp4"), 60, super::now, None);
    thread::scope(|s| {
        let r = &recorder;
        s.spawn(move || {
            for _ in 0..1000 { if r.elapsed() > 0 { break; } thread::sleep(Duration::from_millis(5)); } // jamais, si rien ne s'ouvre
            during(r);
            r.stop();
        });
        recorder.run(&Files, |_, part| film(&recorder, part, request)).unwrap()
    })
}
fn seconds(time: f64) -> impl FnOnce(&Recorder) { move |_| thread::sleep(Duration::from_secs_f64(time)) }

/// Numéros du faux écran, images par image, et heures des éclairs et des bips, en millisecondes. Un éclair est entre l'image d'avant et la première qui le montre : sur un ordinateur occupé, des images manquent.
fn read_back(path: &Path) -> (Vec<i64>, Vec<(f64, f64)>, Vec<f64>) {
    let (mut numbers, mut flashes, mut lit, mut before) = (vec![], vec![], false, 0.0);
    reading::pictures(path, |p| {
        numbers.push(p.number((0, 0)));
        let now = p.at(128, 224)[0] > 126;
        let time = p.time as f64 / 1e4;
        if now && !lit { flashes.push((before, time)); }
        (lit, before) = (now, time);
    }).unwrap();
    (numbers, flashes, reading::beeps(&reading::sound(path).unwrap()))
}

#[test]
fn a_zone_over_two_screens_is_filmed_with_sound_and_without_its_pause() {
    for hardware in [true, false] {
        let folder = Folder::new();
        let mut filmed = 0.0; // mesuré : un ordinateur occupé dort plus longtemps que demandé
        let done = record(&folder, request(hardware), |r| {
            let (late, start) = (r.elapsed() as f64 / 1e7, Instant::now());
            thread::sleep(Duration::from_millis(3000));
            r.pause();
            filmed = late + start.elapsed().as_secs_f64();
            thread::sleep(Duration::from_millis(1700));
            r.resume();
            let start = Instant::now();
            thread::sleep(Duration::from_millis(2500));
            filmed += start.elapsed().as_secs_f64();
        });
        assert_eq!((RecordingEnd::Normal, true, false), (done.end, done.ordinary, done.sound_lost));
        assert!((done.length as f64 / 1e7 - filmed).abs() < 0.2, "{} au lieu de {filmed}", done.length);
        let tracks = Files.measure(&done.path).unwrap();
        assert!(tracks.len() == 2 && (tracks[0].end - done.length).abs() < 200_000 + done.dropped as i64 * 170_000 && (tracks[1].end - done.length).abs() < 500_000, "{tracks:?} {}", done.length);
        let (numbers, flashes, beeps) = read_back(&done.path);
        assert_eq!(1, numbers.windows(2).filter(|w| w[1] - w[0] > 60).count(), "{numbers:?}"); // la pause
        assert!(numbers.windows(2).all(|w| w[1] >= w[0]));
        println!("matériel {} : {} images, {} perdues, {} répétées ; éclairs {flashes:.0?}, bips {beeps:.0?}", done.hardware, done.frames, done.dropped, numbers.windows(2).filter(|w| w[0] == w[1]).count());
        for (before, f) in flashes.iter().filter(|(_, f)| *f > 300.0 && (f - 3000.0).abs() > 100.0) { assert!(beeps.iter().any(|b| *b > before - 28.0 && b - f < 45.0), "éclair entre {before} et {f} ms, bips {beeps:?}"); }
    }
}

/// Une fenêtre, que l'on ferme pendant qu'elle est filmée.
struct Closing(Instant);
impl Scene for Closing {
    fn zone(&self) -> Option<PixelRect> { None }
    fn views(&mut self) -> windows::core::Result<Vec<View>> { Ok(vec![View { item: None, place: PixelRect::new(0, 0, 901, 507), look: Look::default() }]) }
    fn is_gone(&mut self, _: bool) -> bool { self.0.elapsed() > Duration::from_secs(3) }
    fn input(&mut self) -> Input { Input { pointer: (0, 0), inside: false, typing: false, origin: (0, 0) } }
    fn key(&mut self, _: u16) -> (bool, bool) { (false, false) }
}

#[test]
fn a_window_is_filmed_at_its_size_until_it_closes() {
    let folder = Folder::new();
    let done = record(&folder, Request { open: Box::new(|| Ok(Box::new(Closing(Instant::now())))), sounds: vec![], ..request(true) }, seconds(4.0));
    assert_eq!((RecordingEnd::Normal, true), (done.end, done.ordinary));
    assert!((1.0..3.5).contains(&(done.length as f64 / 1e7)), "{}", done.length);
    let mut size = (0, 0);
    reading::pictures(&done.path, |p| size = (p.pitch, p.rows)).unwrap();
    assert!((900..=912).contains(&size.0) && (506..=512).contains(&size.1), "{size:?}"); // taille codée, multiple de 16
}

/// L'encodeur s'ouvre, puis refuse la vingtième image : la vidéo repart avec celui de Windows.
#[test]
fn a_graphics_encoder_that_fails_on_its_first_frames_is_replaced() {
    BROKEN.with(|b| b.set(20));
    let folder = Folder::new();
    let done = record(&folder, request(true), |r| {
        for _ in 0..1000 { if r.hardware() == Some(false) { break; } thread::sleep(Duration::from_millis(10)); } // d'autres essais retiennent parfois les encodeurs
        thread::sleep(Duration::from_millis(2500));
    });
    BROKEN.with(|b| b.set(i64::MAX));
    assert_eq!((RecordingEnd::Normal, false, true), (done.end, done.hardware, done.ordinary));
    let (numbers, _, _) = read_back(&done.path);
    assert!(numbers.len() > 10 && numbers.windows(2).all(|w| (0..60).contains(&(w[1] - w[0]))), "{numbers:?}");
    assert_eq!(numbers.len() as u64, done.frames);
}

/// En cours de route, ce qui précède est gardé.
#[test]
fn a_failure_later_on_keeps_what_was_filmed() {
    BROKEN.with(|b| b.set(90));
    let folder = Folder::new();
    let done = record(&folder, request(true), seconds(3.0));
    BROKEN.with(|b| b.set(i64::MAX));
    if !done.hardware { return; } // rien à faire échouer sans carte graphique
    assert_eq!((RecordingEnd::Failed, true), (done.end, done.ordinary));
    assert!((done.length as f64 / 1e7 - 1.5).abs() < 0.1, "{}", done.length);
    assert!(!part_of(&done.path).exists());
}

#[test]
fn a_click_and_the_webcam_are_in_the_video() {
    let folder = Folder::new();
    let camera = Arc::new(Webcam::default());
    camera.put(64, 36, |to| for p in to.as_chunks_mut::<4>().0 { *p = [0, 0, 255, 0]; });
    let look = WebcamLook::default();
    let done = record(&folder, Request { marks: Some(InputMarks::new(true, false, false, None)), camera: Some((camera, look)), ..request(true) }, seconds(1.0));
    let face = look.place_in(ZONE);
    let mut last = [[0; 3]; 2];
    reading::pictures(&done.path, |p| last = [p.at(800, 300), p.at((face.x + face.width / 2) as usize, (face.y + face.height / 2) as usize)]).unwrap();
    let [click, webcam] = last;
    assert!(click[1] < 110 && click[2] > 130, "ambre : {click:?}");
    assert!(webcam[2] > 220 && webcam[0] < 80, "rouge : {webcam:?}");
}

#[test]
fn an_unreadable_file_is_told_from_a_missing_one() {
    let folder = Folder::new();
    std::fs::write(folder.at("faux.mp4"), b"pas une video").unwrap();
    assert_eq!(std::io::ErrorKind::InvalidData, Files.measure(&folder.at("faux.mp4")).unwrap_err().kind());
    assert_eq!(std::io::ErrorKind::NotFound, Files.measure(&folder.at("absent.mp4")).unwrap_err().kind());
    assert!((1 << 20..u64::MAX).contains(&Files.free(&folder.0)));
    assert_eq!(std::io::ErrorKind::StorageFull, mf::io(windows::core::HRESULT(0x80070070u32 as i32).into()).kind());
}
