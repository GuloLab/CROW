//! Découpe, annulation, réglages d'export et décisions de l'export, avec un encodeur simulé.
mod common;

use common::Folder;
use crow_media::{cut::{VideoCut, frames}, options::*, recording::{VideoQuality, bitrate}, rules::*, session::VideoSession, sound_track::RATE};
use std::{fs, io};

fn show(c: &VideoCut) -> String { c.kept().iter().map(|r| format!("{}-{}", r.from, r.to)).collect::<Vec<_>>().join(" ") }

#[test]
fn passages_join_and_come_back() {
    let c = VideoCut::new(100).remove(frames(10, 20)).remove(frames(40, 50));
    assert_eq!("0-10 20-40 50-100", show(&c));
    assert_eq!(80, c.kept_frames());
    assert_eq!("0-10 50-100", show(&c.remove(frames(20, 40))));
    assert_eq!("0-5 60-100", show(&c.remove(frames(5, 60))));
    assert_eq!("0-10 20-40 45-100", show(&c.restore(frames(45, 50))));
    assert_eq!("0-10 12-15 20-40 50-100", show(&c.restore(frames(12, 15))));
    assert_eq!("0-100", show(&c.restore(frames(0, 100))));
    assert_eq!(c, c.remove(frames(0, 100))); // il resterait une vidéo vide
    assert_eq!(c, c.remove(frames(30, 30)));
    assert_eq!("0-10 20-40 50-90", show(&c.remove(frames(90, 5000))));
}

#[test]
fn ends_move_without_touching_the_middle() {
    let c = VideoCut::new(100).remove(frames(40, 50)).move_start(10).move_end(90);
    assert_eq!("10-40 50-90", show(&c));
    assert_eq!(frames(10, 90), c.span());
    assert_eq!("3-40 50-90", show(&c.move_start(3)));
    assert_eq!("0-40 50-100", show(&c.move_start(-5).move_end(500)));
    assert_eq!("60-90", show(&c.move_start(60)));
    assert_eq!("89-90", show(&c.move_start(95))); // il reste toujours une image
    assert_eq!("10-11", show(&c.move_end(0)));
}

#[test]
fn playback_skips_what_is_removed() {
    let c = VideoCut::new(100).remove(frames(0, 10)).remove(frames(40, 50)).remove(frames(90, 100));
    assert_eq!([Some(10), Some(39), Some(50), None], [0, 39, 40, 90].map(|f| c.next_kept(f)));
    assert_eq!([0, 0, 29, 30, 30, 70], [0, 10, 39, 45, 50, 99].map(|f| c.rank_of(f)));
}

#[test]
fn selecting_and_removing_works_like_text() {
    let mut s = VideoSession::new(100);
    s.move_to(20, false);
    s.move_to(25, true);
    s.move_to(10, true);
    assert_eq!(Some(frames(10, 20)), s.selection());
    assert_eq!(None, s.restorable());
    s.remove();
    assert_eq!(("0-10 20-100".to_string(), 10, None), (show(s.cut()), s.position(), s.selection()));
    assert_eq!(Some(frames(10, 20)), s.restorable());
    s.move_to(0, false);
    s.move_to(100, true);
    assert!(!s.can_remove()); // plus rien ne resterait
    s.move_to(12, false);
    s.move_to(18, true);
    assert!(!s.can_remove()); // déjà retiré
    s.restore();
    assert_eq!("0-10 12-18 20-100", show(s.cut()));
    s.undo();
    assert_eq!("0-10 20-100", show(s.cut()));
    s.undo();
    assert_eq!("0-100", show(s.cut()));
    assert!(!s.can_undo());
    s.redo();
    s.redo();
    assert_eq!("0-10 12-18 20-100", show(s.cut()));
    s.move_to(50, false);
    s.move_to(60, true);
    s.remove();
    assert!(!s.can_redo());
}

#[test]
fn dragging_an_end_is_one_step() {
    let mut s = VideoSession::new(100);
    s.grab();
    for f in 0..=30 { s.trim(true, f); }
    s.release();
    assert_eq!(("30-100".to_string(), 30), (show(s.cut()), s.position()));
    s.grab();
    s.release(); // cliqué sans bouger
    s.undo();
    assert_eq!("0-100", show(s.cut()));
    assert!(!s.can_undo());
    s.grab();
    s.trim(false, 80);
    s.release();
    assert_eq!(("0-80".to_string(), 80), (show(s.cut()), s.position()));
    assert_eq!(Some(frames(80, 100)), s.restorable());
}

#[test]
fn playback_keeps_the_selection() {
    let mut s = VideoSession::new(100);
    s.move_to(20, false);
    s.move_to(30, true);
    s.follow(55);
    assert_eq!(Some(frames(20, 30)), s.selection());
    s.move_to(60, true); // repart du repère
    assert_eq!(Some(frames(55, 60)), s.selection());
}

fn screen() -> VideoInfo { VideoInfo { path: "a.mp4".into(), width: 2560, height: 1440, fps: 60, frames: 3600, has_sound: true } } // une minute
fn base() -> VideoExportOptions { VideoExportOptions::default() }
fn close(a: f64, b: u32) { assert!((a - b as f64).abs() <= 1.0, "{a} {b}"); }

#[test]
fn picture_is_even_in_proportion_and_never_larger() {
    for (width, height, high, wide, w, h) in [
        (2560, 1440, None, None, 2560, 1440),
        (2560, 1440, Some(1080), None, 1920, 1080),
        (2560, 1440, Some(2160), None, 2560, 1440), // jamais agrandie
        (2560, 1440, None, Some(4000), 2560, 1440),
        (3440, 1440, Some(480), None, 1146, 480),
        (1399, 503, None, Some(401), 400, 144), // toujours paire
        (2560, 1440, None, Some(10), 170, 96), // assez grande pour les encodeurs
        (500, 1200, Some(720), None, 300, 720),
        (2560, 1440, Some(720), Some(400), 1280, 720), // la hauteur l'emporte
    ] {
        let o = VideoExportOptions { height: high, width: wide, ..base() };
        assert_eq!((w, h), o.size_of(&VideoInfo { width, height, ..screen() }));
    }
}

#[test]
fn rate_never_exceeds_the_original() {
    for (original, asked, fps) in [(60, None, 60), (60, Some(24), 24), (30, Some(60), 30)] {
        let video = VideoInfo { fps: original, ..screen() };
        assert_eq!(fps, VideoExportOptions { fps: asked, ..base() }.fps_of(&video));
        assert_eq!(10, VideoExportOptions { format: VideoFormat::Gif, fps: asked, ..base() }.fps_of(&video));
    }
}

#[test]
fn asked_size_gives_the_rate_sound_included() {
    let o = VideoExportOptions { mode: RateMode::Size, megabytes: 10.0, sound_rate: 128, ..base() };
    close(10.0 * 8e6 * 0.97 / 60.0 - 128_000.0, o.bits(&screen(), 3600).unwrap());
    close(10.0 * 8e6 * 0.97 / 60.0, VideoExportOptions { sound: false, ..o }.bits(&screen(), 3600).unwrap());
    close(10.0 * 8e6 * 0.97 / 60.0, o.bits(&VideoInfo { has_sound: false, ..screen() }, 3600).unwrap());
    close(10.0 * 8e6 * 0.97 / 30.0 - 128_000.0, o.bits(&screen(), 1800).unwrap()); // la durée gardée, et non celle de l'original
    assert_eq!(None, o.bits(&screen(), 36_000)); // dix minutes en 10 Mo : 1 kbit/s
    assert!(!o.fits(&screen(), 36_000));
    assert!(o.is_poor(&screen(), 3600));
    assert!(!VideoExportOptions { height: Some(480), fps: Some(15), ..o }.is_poor(&screen(), 3600));
}

#[test]
fn quality_seventy_five_is_the_normal_quality_of_a_recording() {
    close(bitrate(2560, 1440, 60, VideoQuality::Normal) as f64, base().bits(&screen(), 3600).unwrap());
    close(bitrate(2560, 1440, 60, VideoQuality::High) as f64, VideoExportOptions { quality: 100, ..base() }.bits(&screen(), 3600).unwrap());
    let quantizer = |q| coding(&VideoExportOptions { quality: q, ..base() }, 0).quantizer();
    assert_eq!((14, 21, 42), (quantizer(100), quantizer(75), quantizer(1)));
}

#[test]
fn presets_are_recognized_whatever_the_unused_choices() {
    for preset in ExportPreset::ALL {
        let o = VideoExportOptions::of(preset);
        assert_eq!(Some(preset), o.preset());
        assert_eq!(o, o.sane());
        assert_eq!(Some(preset), VideoExportOptions { encoder: EncoderChoice::Software, megabits: 42.0, ..o }.preset());
    }
    assert_eq!(None, VideoExportOptions { quality: 33, ..base() }.preset());
    assert_eq!(Some(ExportPreset::ShortGif), VideoExportOptions { quality: 3, ..VideoExportOptions::of(ExportPreset::ShortGif) }.preset());
    assert_eq!(None, VideoExportOptions { megabytes: 25.0, ..VideoExportOptions::of(ExportPreset::Light) }.preset());
}

#[test]
fn odd_settings_are_put_right() {
    let odd = VideoExportOptions { quality: 9000, megabytes: -5.0, height: Some(0), fps: Some(-3), sound_rate: 1000, gif_width: 1, gif_fps: 0, ..base() };
    assert_eq!(VideoExportOptions { quality: 100, megabytes: 0.1, sound_rate: 256, gif_width: 160, gif_fps: 1, ..base() }, odd.sane());
}

#[test]
fn only_a_video_with_sound_has_sound_to_export() {
    let o = VideoExportOptions { format: VideoFormat::Sound, ..base() };
    assert!(o.fits(&screen(), 3600));
    assert!(!o.fits(&VideoInfo { has_sound: false, ..screen() }, 3600));
    assert!(!VideoExportOptions { format: VideoFormat::Gif, ..base() }.has_sound(&screen()));
}

#[test]
fn extracts_hold_only_kept_images() {
    assert_eq!(vec![VideoCut::new(200)], extracts(&VideoCut::new(200), 30)); // courte : en entier
    let cut = VideoCut::new(2000).move_start(15).remove(frames(30, 700)).remove(frames(1970, 1990));
    let parts = extracts(&cut, 30);
    assert_eq!(3, parts.len());
    assert!(parts.iter().all(|e| e.kept_frames() == 60));
    let all: Vec<i32> = parts.iter().flat_map(VideoCut::kept).flat_map(|r| r.from..r.to).collect();
    assert_eq!(180, all.iter().collect::<std::collections::HashSet<_>>().len());
    assert!(all.iter().all(|f| cut.kept().iter().any(|r| r.contains(*f))));
    assert_eq!((15, 1999), (all[0], all[179]));
}

/// Encodeur simulé : le fichier pèse le débit fois la durée, sans descendre sous `floor`.
fn fake(video: &VideoInfo, cut: &VideoCut, path: &std::path::Path, bits: u32, floor: u64) -> io::Result<()> {
    fs::write(path, vec![0; ((bits as f64 * video.seconds_of(cut.kept_frames()) / 8.0 * 1.3) as u64).max(floor) as usize])
}

#[test]
fn asked_size_is_never_exceeded_and_the_final_name_appears_only_when_complete() {
    let folder = Folder::new();
    let (video, cut, path) = (screen(), VideoCut::new(3600), folder.at("a.mp4"));
    let o = VideoExportOptions { mode: RateMode::Size, megabytes: 1.0, sound: false, ..base() };
    let mut tries = 0;
    export(&video, &cut, &path, &o, |p, bits| { tries += 1; assert!(p.ends_with("a.mp4.tmp.mp4")); fake(&video, &cut, p, bits, 0) }).unwrap();
    assert_eq!((2, vec!["a.mp4".to_string()]), (tries, folder.names()));
    assert!(fs::metadata(&path).unwrap().len() <= 1_000_000);

    let low = export(&video, &cut, &folder.at("b.mp4"), &o, |p, bits| fake(&video, &cut, p, bits, 2_000_000));
    assert!(matches!(low, Err(ExportError::TooLow)));
    let small = export(&video, &cut, &folder.at("b.mp4"), &VideoExportOptions { megabytes: 0.1, ..o }, |_, _| panic!("rien à encoder"));
    assert!(matches!(small, Err(ExportError::TooSmall)));
    let stopped = export(&video, &cut, &folder.at("b.mp4"), &base(), |p, _| { fs::write(p, b"x")?; Err(io::ErrorKind::Interrupted.into()) });
    assert!(matches!(stopped, Err(ExportError::Failed(e)) if e.kind() == io::ErrorKind::Interrupted));
    let taken = export(&video, &cut, &path, &base(), |p, _| fs::write(p, b"x"));
    assert!(matches!(taken, Err(ExportError::Failed(e)) if e.kind() == io::ErrorKind::AlreadyExists));
    assert_eq!(vec!["a.mp4".to_string()], folder.names());
}

#[test]
fn size_is_foreseen_from_extracts_and_counts_a_gif_first_image_once() {
    let folder = Folder::new();
    let video = VideoInfo { fps: 30, ..screen() };
    let cut = VideoCut::new(3000);
    let weigh = |o: &VideoExportOptions, per_image: u64, first: u64| {
        estimate(&video, &cut, o, &folder.0, |part, path, _| fs::write(path, vec![0; (first + per_image * part.kept_frames() as u64) as usize])).unwrap()
    };
    assert_eq!(300_000, weigh(&base(), 100, 0));
    // GIF : la première image (50 100) une fois, puis trois extraits de 59 autres images chacun, étendus de 180 à 3 000.
    let gif = VideoExportOptions { format: VideoFormat::Gif, ..base() };
    assert_eq!(50_100 + 3 * 59 * 100 * 3000 / 180, weigh(&gif, 100, 50_000));
    assert_eq!(2_400_000, estimate(&video, &cut, &VideoExportOptions { format: VideoFormat::Sound, ..base() }, &folder.0, |_, _, _| panic!()).unwrap());
    assert!(folder.names().is_empty());
}

#[test]
fn encoders_are_tried_once_and_the_card_is_optional() {
    let mut tries = 0;
    assert!(works(VideoFormat::Av1, true, || { tries += 1; true }));
    assert!(works(VideoFormat::Av1, true, || { tries += 1; false }));
    assert_eq!(1, tries);

    let open = |choice, card: io::Result<bool>| {
        let mut card = Some(card);
        open_encoder(choice, |hardware| if hardware { card.take().unwrap().map(|h| ((), h)) } else { Ok(((), false)) }).map(|f| f.1).map_err(|e| e.kind())
    };
    assert_eq!(Ok(true), open(EncoderChoice::Auto, Ok(true)));
    assert_eq!(Ok(false), open(EncoderChoice::Auto, Err(io::ErrorKind::Other.into())));
    assert_eq!(Ok(false), open(EncoderChoice::Software, Ok(true)));
    assert_eq!(Err(io::ErrorKind::Unsupported), open(EncoderChoice::Hardware, Ok(false)));
}

#[test]
fn reads_only_inside_the_picture() {
    for (length, pitch, rows, fits) in [
        (640 * 360 * 3 / 2, 640, 360, true), (640 * 368 * 3 / 2, 640, 368, true), (640 * 360 * 3 / 2 - 1, 640, 360, false), (320 * 180 * 3 / 2, 320, 180, false),
        (i32::MAX as i64, 639, 360, false), (i32::MAX as i64, 640, 359, false), (i32::MAX as i64, i32::MAX, i32::MAX, false), (i32::MAX as i64, -640, 360, false),
    ] {
        assert_eq!(fits, picture_fits(length, pitch, rows, 640, 360));
    }
    assert_eq!((0xFF00_0000, 0xFFFF_FFFF), (bgra_from_nv12(16, 128, 128), bgra_from_nv12(235, 128, 128)));
}

#[test]
fn kept_sound_is_faded_at_each_cut_and_ends_with_the_picture() {
    let video = VideoInfo { fps: 10, frames: 100, ..screen() };
    let cut = VideoCut::new(100).remove(frames(20, 50));
    let frame = RATE as i64 / 10;
    // Des blocs d'une image, qui manquent entre les images 60 et 70 et après la 90e.
    let read = |from: i64| (from / frame..90).filter(|n| !(60..70).contains(n)).map(move |n| Ok((n * frame, vec![1.0; frame as usize * 2])));
    let sound: Vec<f32> = kept_sound(&video, &cut, read).flat_map(Result::unwrap).step_by(2).collect();
    assert_eq!(70 * frame as usize, sound.len());
    let at = |f: i64| sound[(f * frame) as usize];
    assert_eq!((1.0, 1.0), (sound[0], at(10))); // pas de fondu au début de l'original
    let joint = (20 * frame) as usize;
    assert_eq!((1.0 / FADE as f32, 1.0 / FADE as f32, 1.0), (sound[joint - 1], sound[joint], sound[joint + FADE as usize]));
    assert_eq!((0.0, 0.0, 1.0), (at(30), at(65), at(45))); // les trous restent à leur place : images 60 à 70, puis après la 90e
}
