//! Reprise des vidéos interrompues, fin d'un enregistrement et GIF, avec des fichiers simulés : aucun encodeur, aucun écran.
mod common;

use common::Folder;
use crow_media::{TICKS_PER_SECOND as SECOND, gif::GifWriter, lost::{self, Outcome, RESERVE, Track, VideoFiles}, recording::*, sound_track::SoundState};
use std::{fs, io, path::Path, sync::{Arc, atomic::{AtomicI64, AtomicU64, Ordering::Relaxed}}};

/// Une « vidéo » est une suite de boîtes MP4 ; chaque fragment (`moof`) vaut une image d'une demi-seconde.
struct Fake(AtomicU64);
impl Fake {
    fn new() -> Fake { Fake(u64::MAX.into()) }
}
impl VideoFiles for Fake {
    fn free(&self, _: &Path) -> u64 { self.0.load(Relaxed) }
    fn remux(&self, from: &Path, to: &Path) -> io::Result<()> { fs::copy(from, to).map(|_| ()) }
    fn measure(&self, path: &Path) -> io::Result<Vec<Track>> {
        let bytes = fs::read(path)?;
        if bytes.get(4..8) != Some(b"ftyp") { return Err(io::ErrorKind::InvalidData.into()); }
        let count = bytes.windows(4).filter(|w| w == b"moof").count() as u64;
        Ok(vec![Track { count, end: count as i64 * SECOND / 2 }])
    }
}

fn boxed(name: &[u8; 4], size: u32) -> Vec<u8> {
    let mut all = size.to_be_bytes().to_vec();
    all.extend(name);
    all.resize(size as usize, 1);
    all
}
fn film(fragments: usize) -> Vec<u8> {
    let mut all = boxed(b"ftyp", 24);
    for _ in 0..fragments { all.extend(boxed(b"moof", 100)); all.extend(boxed(b"mdat", 20_000)); }
    all
}
fn part(folder: &Folder, bytes: &[u8]) -> std::path::PathBuf {
    let part = folder.at("x.part.mp4");
    fs::write(&part, bytes).unwrap();
    part
}

#[test]
fn a_video_cut_anywhere_is_recovered_up_to_there() {
    let (folder, whole) = (Folder::new(), film(20));
    for zeros in [0, 50_000, 3_000_000] {
        for at in [0.25, 0.5, 0.73, 0.9, 0.9999] {
            let kept = (whole.len() as f64 * at) as usize;
            let mut bytes = whole[..kept].to_vec();
            bytes.resize(kept + zeros, 0);
            let done = lost::recover(&Fake::new(), &part(&folder, &bytes));
            assert_eq!((Outcome::Recovered, vec!["x.mp4".to_string()]), (done.outcome, folder.names()));
            if zeros > 0 { // coupé avant le dernier fragment entamé
                assert!(done.trimmed > 0);
                assert_eq!(0, (fs::metadata(&done.path).unwrap().len() as usize - 24) % 20_100);
            }
            assert!((done.length as f64 / SECOND as f64 - 10.0 * at).abs() < 1.0);
            fs::remove_file(done.path).unwrap();
        }
    }
}

#[test]
fn nothing_filmed_leaves_nothing_and_an_unreadable_video_is_kept() {
    let (folder, whole) = (Folder::new(), film(1));
    for kept in [0, 20, 24] {
        for zeros in [0, 40_000] {
            let mut bytes = whole[..kept].to_vec();
            bytes.resize(kept + zeros, 0);
            assert_eq!(Outcome::Empty, lost::recover(&Fake::new(), &part(&folder, &bytes)).outcome);
            assert!(folder.names().is_empty());
        }
    }
    let bytes: Vec<u8> = (0..300_000u32).map(|i| (i * 7) as u8).collect();
    assert_eq!(Outcome::Damaged, lost::recover(&Fake::new(), &part(&folder, &bytes)).outcome);
    assert_eq!(vec!["x_abîmée.mp4".to_string()], folder.names());
    assert_eq!(bytes, fs::read(folder.at("x_abîmée.mp4")).unwrap());
    assert!(lost::find(&folder.0).unwrap().is_empty());
    assert!(lost::find(&folder.at("absent")).unwrap().is_empty());
}

#[test]
fn images_after_a_hole_of_zeros_are_not_cut_off() {
    let folder = Folder::new();
    let holed = [film(10), vec![0; 50_000], film(10)].concat();
    let done = lost::recover(&Fake::new(), &part(&folder, &holed));
    assert_eq!(holed.len() as u64, fs::metadata(done.path).unwrap().len());
}

#[test]
fn a_copy_cut_short_or_already_done_is_not_a_problem() {
    let (folder, whole, files) = (Folder::new(), film(8), Fake::new());
    fs::write(folder.at("x.tmp.mp4"), "copie commencée").unwrap();
    assert_eq!(Outcome::Recovered, lost::recover(&files, &part(&folder, &whole)).outcome);
    assert_eq!(vec!["x.mp4".to_string()], folder.names());
    assert_eq!(folder.at("x.mp4"), lost::recover(&files, &part(&folder, &whole)).path); // copie finie, original pas encore effacé
    assert_eq!(vec!["x.mp4".to_string()], folder.names());

    fs::write(folder.at("x.mp4"), film(1)).unwrap(); // un autre fichier
    assert_eq!(folder.at("x_2.mp4"), lost::recover(&files, &part(&folder, &whole)).path);
    assert_eq!(film(1), fs::read(folder.at("x.mp4")).unwrap());
    assert!(lost::is_work(Path::new("a.PART.mp4")) && lost::is_work(Path::new("a.tmp.mp4")) && !lost::is_work(Path::new("a.mp4")));
}

#[test]
fn without_room_or_access_the_video_waits() {
    let (folder, files) = (Folder::new(), Fake::new());
    let part = part(&folder, &film(8));
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        let _held = fs::OpenOptions::new().read(true).share_mode(1).open(&part).unwrap();
        assert_eq!(Outcome::Waiting, lost::recover(&files, &part).outcome); // encore filmée
    }
    files.0.store(RESERVE + 1000, Relaxed);
    assert_eq!(Outcome::Waiting, lost::recover(&files, &part).outcome);
    assert_eq!(vec!["x.part.mp4".to_string()], folder.names());
    files.0.store(u64::MAX, Relaxed);
    assert_eq!(Outcome::Recovered, lost::recover(&files, &part).outcome);
}

#[test]
fn a_misplaced_fragment_is_put_back() {
    assert_eq!(0, lost::placed(0, None));
    assert_eq!(8_999_999, lost::placed(10_000_000, Some(8_999_999))); // Windows Server 2025 : l'heure de l'image clé, donnée à tout le fragment
    assert_eq!(9_000_000, lost::placed(9_000_000, Some(8_999_999))); // arrondi
}

#[test]
fn video_size_suits_the_encoder() {
    // Niveau 5.2 : à 60 images par seconde, un écran de 4096 × 2304 ou de 5120 × 2880 est trop grand pour l'encodeur.
    for (width, height, fps, w, h) in [(2560, 1440, 60, 2560, 1440), (801, 601, 60, 800, 600), (8560, 1440, 60, 4096, 688), (21, 13, 60, 160, 96), (3840, 2160, 60, 3840, 2160), (4096, 2160, 60, 4096, 2160),
        (4096, 2304, 30, 4096, 2304), (4096, 2304, 60, 3950, 2220), (5120, 2880, 60, 3950, 2220), (5120, 2880, 30, 4096, 2304)] {
        assert_eq!((w, h), size_of(width, height, fps));
        let content = crow_core::PixelRect::new(-500, 40, width, height);
        let place = place_in(content, content, w, h);
        assert!(place.width <= w as f32 + 1.0 && place.height <= h as f32 + 1.0);
        assert!((place.x - (w as f32 - place.width - place.x)).abs() <= 2.0); // centré
        if width < 2000 { assert!(width - place.width as i32 <= 1); } // taille réelle, au pixel impair près
    }
}

static NOW: AtomicI64 = AtomicI64::new(SECOND);
fn now() -> i64 { NOW.load(Relaxed) }

#[test]
fn filmed_time_is_right_pauses_are_cut_out_and_missing_sound_is_said() {
    let (folder, files) = (Folder::new(), Fake::new());
    let recorder = Recorder::new(folder.at("a.mp4"), 60, now, None);
    let done = recorder.run(&files, |r, path| {
        assert_eq!(folder.at("a.part.mp4"), path);
        let sound = SoundState::new(false);
        sound.opened(false);
        r.set_sounds(vec![sound]);
        r.set_hardware(false);
        assert!(r.is_missing(false) && !r.is_missing(true) && !r.is_microphone_mute());
        r.clock().start(now());
        NOW.fetch_add(SECOND, Relaxed);
        r.pause();
        NOW.fetch_add(7 * SECOND, Relaxed);
        r.resume();
        NOW.fetch_add(SECOND, Relaxed);
        assert_eq!((2 * SECOND, 2 * 48_000 - 9600), (r.elapsed(), r.sound_due()));
        r.stop();
        assert!(r.wait_stop(std::time::Duration::from_secs(5)));
        fs::write(path, film(4))?;
        Ok(Filmed { frames: 118, dropped: 2, hardware: false, finished: true })
    }).unwrap();
    assert_eq!((folder.at("a.mp4"), 2 * SECOND, RecordingEnd::Normal, true, true, false), (done.path, done.length, done.end, done.ordinary, done.sound_lost, done.hardware));
    assert_eq!(vec!["a.mp4".to_string()], folder.names());
}

#[test]
fn a_failed_recording_keeps_what_was_filmed() {
    let (folder, files) = (Folder::new(), Fake::new());
    let film_then = |name: &str, finished, free: u64| {
        files.0.store(u64::MAX, Relaxed);
        Recorder::new(folder.at(name), 60, now, None).run(&files, |r, path| {
            fs::write(path, film(4))?;
            r.cut(&lost::full());
            r.cut(&io::ErrorKind::Other.into()); // la première raison reste
            files.0.store(free, Relaxed);
            Ok(Filmed { frames: 60, dropped: 0, hardware: true, finished })
        }).unwrap()
    };
    // Plus de place pour la copie : l'original bien fermé prend le nom final, mal fermé il attend.
    let closed = film_then("b.mp4", true, 0);
    assert_eq!((folder.at("b.mp4"), false, RecordingEnd::DiskFull, Some(io::ErrorKind::StorageFull)), (closed.path, closed.ordinary, closed.end, closed.copy_error));
    let open = film_then("c.mp4", false, 0);
    assert_eq!((folder.at("c.part.mp4"), false), (open.path, open.ordinary));

    files.0.store(RESERVE - 1, Relaxed);
    let refused = Recorder::new(folder.at("d.mp4"), 60, now, None).run(&files, |_, _| panic!("ne filme pas"));
    assert!(lost::is_full(&refused.unwrap_err()));
    files.0.store(u64::MAX, Relaxed);
    let nothing = Recorder::new(folder.at("e.mp4"), 60, now, None).run(&files, |_, path| { fs::write(path, [])?; Err(io::ErrorKind::Other.into()) });
    assert!(nothing.is_err());
    assert_eq!(vec!["b.mp4".to_string(), "c.part.mp4".to_string()], folder.names());
}

#[test]
fn the_camera_is_closed_when_the_last_image_is_in_and_a_full_disk_stops() {
    let (folder, files) = (Folder::new(), Fake::new());
    let camera = Arc::new(crow_media::webcam::Webcam::default());
    let done = Recorder::new(folder.at("a.mp4"), 30, now, Some(camera.clone())).run(&files, |r, path| {
        fs::write(path, film(1))?;
        files.0.store(RESERVE - 1, Relaxed); // contrôlé chaque seconde, à part
        assert!(r.wait_stop(std::time::Duration::from_secs(5)));
        files.0.store(u64::MAX, Relaxed);
        Ok(Filmed { frames: 30, dropped: 0, hardware: false, finished: true })
    }).unwrap();
    assert_eq!(RecordingEnd::DiskFull, done.end);
    assert!(camera.is_closed());
}

/// Relu par Skia, images superposées.
fn decode(gif: &[u8]) -> (i32, i32, Vec<(Vec<u32>, i32)>) {
    let mut codec = skia_safe::Codec::from_data(skia_safe::Data::new_copy(gif)).unwrap();
    let (w, h) = (codec.info().width(), codec.info().height());
    let info = crow_core::Bitmap::info(w, h, false);
    let frames = (0..codec.get_frame_count()).map(|i| {
        let mut bytes = vec![0; info.compute_min_byte_size()];
        let options = skia_safe::codec::Options { zero_initialized: skia_safe::codec::ZeroInitialized::No, subset: None, frame_index: i, prior_frame: None, max_decode_memory: None };
        assert_eq!(skia_safe::codec::Result::Success, codec.get_pixels_with_options(&info, &mut bytes, info.min_row_bytes(), Some(&options)));
        let pixels = bytes.as_chunks::<4>().0.iter().map(|p| u32::from_le_bytes([p[0], p[1], p[2], p[3]])).collect();
        (pixels, codec.get_frame_info(i).unwrap().duration / 10)
    }).collect();
    (w, h, frames)
}

#[test]
fn gif_survives_noise_and_stillness() {
    let (w, h) = (301u32, 97u32);
    let mut s = 1u64;
    let noise: Vec<u32> = (0..w * h).map(|_| { s ^= s << 13; s ^= s >> 7; s ^= s << 17; 0xFF00_0000 | s as u32 & 0xFF_FFFF }).collect();
    let mut photo: Vec<u32> = (0..w * h).map(|i| { let (x, y) = (i % w, i / w); 0xFF00_0000 | (x * 255 / w) << 16 | (y * 255 / h) << 8 | ((x + y) * 255 / (w + h)) }).collect();
    let mut gif = GifWriter::new(vec![], w as i32, h as i32, true);
    gif.add(&noise, 0).unwrap();
    gif.add(&noise, 10).unwrap();
    gif.add(&photo, 20).unwrap();
    photo[0] ^= 0xFF_FFFF;
    gif.add(&photo, 33).unwrap();
    let bytes = gif.finish(50).unwrap();
    assert!(bytes.windows(8).any(|b| b == b"NETSCAPE"));
    let (width, height, frames) = decode(&bytes);
    assert_eq!((w as i32, h as i32), (width, height));
    assert_eq!(vec![20, 13, 17], frames.iter().map(|f| f.1).collect::<Vec<_>>()); // l'image inchangée prolonge la précédente
    assert_eq!(photo[0], frames[2].0[0]);
    let away: f64 = frames[1].0.iter().zip(&photo).skip(1).map(|(a, b)| ((a >> 8 & 0xFF) as f64 - (b >> 8 & 0xFF) as f64).abs()).sum::<f64>() / (w * h - 1) as f64;
    assert!(away <= 5.5, "dégradé : écart moyen {away}");

    let mut once = GifWriter::new(vec![], 4, 4, false);
    once.add(&[0xFF80_4020; 16], 0).unwrap();
    let bytes = once.finish(10).unwrap();
    assert!(!bytes.windows(8).any(|b| b == b"NETSCAPE")); // une seule lecture
    assert_eq!(0xFF80_4020, decode(&bytes).2[0].0[15]);
}
