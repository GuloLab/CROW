//! Texte d'une image, lu sur ce poste par Tesseract : rien n'est envoyé (CAP-19). Ces fonctions bloquent.
//! Tesseract est un programme du système, lancé à chaque lecture : il n'est pas livré avec CROW, et ses langues s'installent à part.
use super::surface::lock;
use crow_core::{Bitmap, Fault, Result, log, screen_text::{self, Lines}, strings};
use std::{io::{Read, Write}, process::{Command, Stdio}, sync::Mutex, time::{Duration, Instant}};

/// À dire quand rien ne sait lire.
pub const MISSING: &str = strings::DESK_TEXT_MISSING;
const PATIENCE: Duration = Duration::from_secs(60);

/// Mots, ligne par ligne, de haut en bas ; `None` si Tesseract n'est pas installé, ou n'a aucune langue.
pub fn lines(image: &Bitmap) -> Option<Lines> {
    let known = languages()?;
    screen_text::lines(image, 32000.0, |large| see(large, &known)).inspect_err(|e| log::error("Lecture du texte", e)).ok()
}
/// Faux s'il n'est pas installé, ou sans langue.
pub fn is_there() -> bool { languages().is_some() }
pub fn text(image: &Bitmap) -> Option<String> { lines(image).map(|l| screen_text::text(&l)) }

/// Cherchées à chaque fois tant qu'il n'y en a pas : l'utilisateur peut installer Tesseract entre-temps.
fn languages() -> Option<String> {
    static KNOWN: Mutex<Option<String>> = Mutex::new(None);
    let mut known = lock(&KNOWN);
    if known.is_none() {
        let listed = order(&["--list-langs"]).stdin(Stdio::null()).stderr(Stdio::null()).output().ok()?;
        *known = screen_text::pick(&String::from_utf8_lossy(&listed.stdout), three_letters(&std::env::var("LC_ALL").or_else(|_| std::env::var("LANG")).unwrap_or_default()));
    }
    known.clone()
}
/// Nom que donne Tesseract à la langue du bureau, pour les plus parlées ; le français et l'anglais sont demandés de toute façon.
fn three_letters(locale: &str) -> &'static str {
    match locale.get(..2).unwrap_or_default() { "de" => "deu", "es" => "spa", "it" => "ita", "pt" => "por", "nl" => "nld", "pl" => "pol", "ru" => "rus", "uk" => "ukr", "cs" => "ces", "ro" => "ron", "sv" => "swe", "da" => "dan", "fi" => "fin", "el" => "ell", "tr" => "tur", "ar" => "ara", "he" => "heb", "hu" => "hun", "ca" => "cat", "ja" => "jpn", "ko" => "kor", "zh" => "chi_sim", "en" => "eng", _ => "fra" }
}

fn order(arguments: &[&str]) -> Command {
    let mut c = Command::new("tesseract");
    super::tray::freed(&mut c).args(arguments).env("OMP_THREAD_LIMIT", "1"); // plusieurs fils ne vont pas plus vite, et occuperaient l'ordinateur pendant la lecture des captures
    c
}

fn see(image: &Bitmap, known: &str) -> Result<Lines> {
    let gray = screen_text::pgm(image);
    for layout in ["3", "11"] { // une page, avec ses colonnes ; à défaut, quelques mots épars
        let found = screen_text::words(&run(&gray, known, layout)?);
        if !found.is_empty() { return Ok(found); }
    }
    Ok(vec![])
}

fn run(image: &[u8], known: &str, layout: &str) -> Result<String> {
    let mut reader = order(&["stdin", "stdout", "-l", known, "--psm", layout, "tsv"]).stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::null()).spawn()?;
    let (input, output) = (reader.stdin.take(), reader.stdout.take());
    std::thread::scope(|s| {
        s.spawn(move || if let Some(mut i) = input { let _ = i.write_all(image); }); // il peut renoncer avant d'avoir tout lu : son code de retour le dira
        let text = s.spawn(move || { let mut t = vec![]; if let Some(mut o) = output { let _ = o.read_to_end(&mut t); } t });
        let start = Instant::now();
        let ended = loop {
            if let Some(code) = reader.try_wait()? { break code.success(); }
            if start.elapsed() > PATIENCE { let _ = reader.kill(); let _ = reader.wait(); break false; }
            std::thread::sleep(Duration::from_millis(10));
        };
        if ended { Ok(String::from_utf8_lossy(&text.join().unwrap_or_default()).into_owned()) } else { Err(Fault::Io(std::io::Error::other("Tesseract"))) }
    })
}
