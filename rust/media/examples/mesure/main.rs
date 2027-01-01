//! Mesure un enregistrement (NFR-03, NFR-04, REC-06). L'écran et le son sont fabriqués : rien n'est filmé ni écouté, sauf avec `reel`.
//!   mesure enregistre fichier.mp4 secondes materiel|logiciel [largeur] [hauteur]
//!   mesure tue dossier secondes materiel|logiciel      enregistre dans un processus fils, le tue, reprend la vidéo
//!   mesure lit fichier.mp4 [ms image.bmp]      images, durée et bips d'une vidéo ; garde l'image de cet instant
//!   mesure reel fichier.mp4 secondes materiel|logiciel [micro]      filme le VRAI écran principal et écoute le VRAI son
#![allow(unsafe_code)]
mod reading;

use crow_core::PixelRect;
use crow_media::{TICKS_PER_SECOND, lost, recording::{Recorder, SoundInput, VideoQuality}, system::{self, device, film::*, file::Files}};
use std::{path::{Path, PathBuf}, thread, time::{Duration, Instant}};
use windows::Win32::{Foundation::{FILETIME, POINT}, Graphics::Gdi::{MONITOR_DEFAULTTOPRIMARY, MonitorFromPoint}, System::{ProcessStatus::*, Threading::*}};

struct Screen { zone: PixelRect, real: bool }
impl Scene for Screen {
    fn zone(&self) -> Option<PixelRect> { Some(self.zone) }
    fn views(&mut self) -> windows::core::Result<Vec<View>> {
        let item = if self.real { Some(device::item(monitor(), false)?) } else { None };
        if let Some(i) = &item { let s = i.Size()?; self.zone = PixelRect::new(0, 0, s.Width, s.Height); }
        Ok(vec![View { item, place: self.zone, look: Look::default() }]) // un écran HDR serait délavé : c'est l'application qui connaît son blanc
    }
    fn is_gone(&mut self, _: bool) -> bool { false }
    fn input(&mut self) -> Input { Input { pointer: (0, 0), inside: false, typing: false, origin: (0, 0) } }
    fn key(&mut self, _: u16) -> (bool, bool) { (false, false) }
}
fn monitor() -> isize { unsafe { MonitorFromPoint(POINT::default(), MONITOR_DEFAULTTOPRIMARY).0 as isize } }

fn memory() -> PROCESS_MEMORY_COUNTERS {
    let mut m = PROCESS_MEMORY_COUNTERS::default();
    unsafe { GetProcessMemoryInfo(GetCurrentProcess(), &mut m, size_of_val(&m) as u32) }.unwrap();
    m
}
/// Secondes de processeur : ce programme, toute la machine, et sa part au repos.
fn processor() -> [f64; 3] {
    let [mut a, mut b, mut kernel, mut user, mut idle, mut kernels, mut users] = [FILETIME::default(); 7];
    unsafe { GetProcessTimes(GetCurrentProcess(), &mut a, &mut b, &mut kernel, &mut user).unwrap(); GetSystemTimes(Some(&mut idle), Some(&mut kernels), Some(&mut users)).unwrap() };
    let s = |t: FILETIME| ((t.dwHighDateTime as u64) << 32 | t.dwLowDateTime as u64) as f64 / 1e7;
    [s(kernel) + s(user), s(kernels) + s(users), s(idle)]
}

fn main() {
    let a: Vec<String> = std::env::args().skip(1).collect();
    let words: Vec<&str> = a.iter().map(String::as_str).collect();
    let number = |i: usize, other: i32| words.get(i).and_then(|v| v.parse().ok()).unwrap_or(other);
    match words[..] {
        ["enregistre", path, seconds, who, ..] => record(path.as_ref(), seconds.parse().unwrap(), who == "materiel", PixelRect::new(0, 0, number(4, 2560), number(5, 1440)), false, false),
        ["reel", path, seconds, who, ..] => record(path.as_ref(), seconds.parse().unwrap(), who == "materiel", PixelRect::default(), true, words.contains(&"micro")),
        ["lit", path, ..] => show(path.as_ref(), words.get(2).map(|ms| (ms.parse::<i64>().unwrap() * 10_000, Path::new(words[3])))),
        ["tue", folder, seconds, who] => kill(folder.as_ref(), seconds.parse().unwrap(), who),
        _ => println!("{}", include_str!("main.rs").lines().take_while(|l| l.starts_with("//!")).map(|l| &l[3..]).collect::<Vec<_>>().join("\n")),
    }
}

fn record(path: &Path, seconds: u64, hardware: bool, zone: PixelRect, real: bool, microphone: bool) {
    let (before, cpu) = (memory().WorkingSetSize, processor());
    let asked = Instant::now();
    let recorder = Recorder::new(path.to_path_buf(), 60, system::now, None);
    let sounds = [false, true].into_iter().filter(|m| !m || microphone).map(|microphone| SoundInput { microphone, device: None }).collect();
    let request = Request { open: Box::new(move || Ok(Box::new(Screen { zone, real }))), quality: VideoQuality::Normal, hardware, marks: None, name: |_| String::new(), camera: None, sounds, test: !real };
    let done = thread::scope(|s| {
        s.spawn(|| {
            while recorder.elapsed() == 0 && asked.elapsed() < Duration::from_secs(10) { thread::sleep(Duration::from_millis(1)); }
            println!("première image après {} ms", asked.elapsed().as_millis());
            for t in 1..=seconds {
                thread::sleep(Duration::from_nanos((t as i64 * TICKS_PER_SECOND - recorder.elapsed()).max(0) as u64 * 100));
                if t == seconds / 2 || t == seconds { let end = processor(); println!("à {t} s : mémoire {} Mo, processeur {:.2} % du total, machine occupée à {:.0} %", memory().WorkingSetSize >> 20, 100.0 * (end[0] - cpu[0]) / (end[1] - cpu[1]), 100.0 - 100.0 * (end[2] - cpu[2]) / (end[1] - cpu[1])); }
            }
            recorder.stop();
        });
        recorder.run(&Files, |_, part| film(&recorder, part, request)).unwrap()
    });
    thread::sleep(Duration::from_secs(1));
    println!("matériel {}, {} images, {} perdues ({:.3} %), durée {:.3} s, fin {:?} ; mémoire avant {} Mo, pointe {} Mo, après {} Mo", done.hardware, done.frames, done.dropped, 100.0 * done.dropped as f64 / (done.frames + done.dropped) as f64, done.length as f64 / 1e7, done.end, before >> 20, memory().PeakWorkingSetSize >> 20, memory().WorkingSetSize >> 20);
    if !real { check(path); }
}

/// Ce que contient une vidéo quelconque.
fn show(path: &Path, keep: Option<(i64, &Path)>) {
    let said = lost::length(&Files, path).unwrap(); // ouvre aussi Media Foundation sur ce fil
    let (mut count, mut end, mut size, mut longest) = (0, 0, (0, 0), 0);
    reading::pictures(path, |p| {
        (count, end, size, longest) = (count + 1, p.time + p.length, (p.pitch, p.rows), longest.max(p.length));
        if let Some((at, to)) = keep && (p.time..p.time + p.length).contains(&at) { std::fs::write(to, p.bmp()).unwrap(); }
    }).unwrap();
    let beeps = reading::sound(path).map(|s| reading::beeps(&s).len());
    println!("{}×{}, {count} images, {:.3} s, durée annoncée {:.3} s, la plus longue {} ms, bips : {}", size.0, size.1, end as f64 / 1e7, said as f64 / 1e7, longest / 10_000, beeps.map_or("pas de son".into(), |b| b.to_string()));
}

/// Numéros du faux écran et écart entre chaque éclair et son bip.
fn check(path: &Path) {
    let (mut numbers, mut flashes, mut lit, mut end, mut hole) = (vec![], vec![], false, 0, (0, 0));
    reading::pictures(path, |p| {
        numbers.push(p.number((0, 0)));
        let now = p.at(128, 224)[0] > 126;
        if now && !lit { flashes.push(p.time as f64 / 1e4); }
        if p.length > hole.0 { hole = (p.length, p.time); }
        (lit, end) = (now, p.time + p.length);
    }).unwrap();
    let steps: Vec<i64> = numbers.windows(2).map(|w| w[1] - w[0]).collect();
    println!("relue : {} images, {:.3} s, {} répétées, {} sautées, {} en désordre ; image la plus longue {:.0} ms, à {:.1} s", numbers.len(), end as f64 / 1e7, steps.iter().filter(|s| **s == 0).count(), steps.iter().filter(|s| **s > 1).map(|s| s - 1).sum::<i64>(), steps.iter().filter(|s| **s < 0).count(), hole.0 as f64 / 1e4, hole.1 as f64 / 1e7);
    let beeps = reading::beeps(&reading::sound(path).unwrap());
    let pairs: Vec<(f64, f64)> = beeps.iter().filter(|b| **b > 500.0).filter_map(|b| flashes.iter().map(|f| b - f).min_by(|a, b| a.abs().total_cmp(&b.abs())).filter(|e| e.abs() < 200.0).map(|e| (b / 3.6e6, e))).collect();
    let n = pairs.len() as f64;
    let (at, gap) = (pairs.iter().map(|p| p.0).sum::<f64>() / n, pairs.iter().map(|p| p.1).sum::<f64>() / n);
    let slope = pairs.iter().map(|p| (p.0 - at) * (p.1 - gap)).sum::<f64>() / pairs.iter().map(|p| (p.0 - at).powi(2)).sum::<f64>();
    println!("son − image : {gap:+.2} ms en moyenne sur {} éclairs, de {:+.2} à {:+.2} ; pente {slope:+.1} ms par heure", pairs.len(), pairs.iter().map(|p| p.1).fold(f64::MAX, f64::min), pairs.iter().map(|p| p.1).fold(f64::MIN, f64::max));
}

/// Coupe notre propre fils en plein enregistrement, puis reprend la vidéo comme au démarrage de CROW.
fn kill(folder: &Path, seconds: u64, who: &str) {
    std::fs::create_dir_all(folder).unwrap();
    let path: PathBuf = folder.join("tuee.mp4");
    let mut child = std::process::Command::new(std::env::current_exe().unwrap()).args(["enregistre".as_ref(), path.as_os_str(), "36000".as_ref(), who.as_ref()]).spawn().unwrap();
    thread::sleep(Duration::from_secs(seconds));
    child.kill().unwrap();
    child.wait().unwrap();
    for part in lost::find(folder).unwrap() {
        println!("tué après {seconds} s ; laissé : {} Mo", std::fs::metadata(&part).unwrap().len() >> 20);
        let r = lost::recover(&Files, &part);
        println!("{:?}, {:.3} s reprises", r.outcome, r.length as f64 / 1e7);
        check(&r.path);
    }
}
