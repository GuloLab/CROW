//! R-3 : la vidéo de CROW tient-elle en Rust ? Prototype jetable. Image et son sont fabriqués : rien n'est filmé, écouté ni joué.
//!   enregistre fichier secondes materiel|logiciel [ppm=100] [brut] [taille=2560x1440] [carte=0] [panne]
//!   verifie fichier [ips=60]
//!   tue fichier secondes materiel|logiciel      enregistre dans un processus fils, le tue, relit
//!   --reel fichier secondes materiel|logiciel [micro]      filme le VRAI écran et écoute le VRAI son
//! « brut » met le son bout à bout sans correction ; « panne » fait échouer l'encodeur matériel une fois ouvert, pour voir le repli.
mod dessin;
mod fichier;
mod reel;
mod son;
mod verifie;

use dessin::Dessin;
use fichier::Fichier;
use son::{CADENCE, Piste};
use std::io::{BufRead, BufReader};
use std::sync::{Arc, atomic::{AtomicBool, AtomicU64, Ordering::Relaxed}};
use std::time::Duration;
use windows::Win32::Foundation::FILETIME;
use windows::Win32::Media::MediaFoundation::{MF_VERSION, MFSTARTUP_FULL, MFStartup};
use windows::Win32::System::{Com::*, Performance::*, Power::*, ProcessStatus::*, Threading::*};
use windows::core::*;

const IPS: u32 = 60;
const DEBIT_1440P: f64 = 24e6; // celui de P-05
const MARGE: i64 = 2_000_000; // le son est mixé 200 ms après coup, pour attendre les blocs en retard

/// QueryPerformanceCounter en unités de 100 ns : l'horloge dont Windows date aussi le son.
pub fn maintenant() -> i64 {
    let (mut t, mut f) = (0, 0);
    unsafe { let _ = (QueryPerformanceCounter(&mut t), QueryPerformanceFrequency(&mut f)); }
    (t as i128 * 10_000_000 / f as i128) as i64
}

/// Minuterie de haute précision : les autres se relâchent quand le programme n'a aucune fenêtre visible.
pub fn attend(heure: i64) {
    thread_local!(static MINUTERIE: windows::Win32::Foundation::HANDLE = unsafe { CreateWaitableTimerExW(None, None, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS.0) }.unwrap());
    let reste = maintenant() - heure; // négatif : à partir de maintenant
    if reste < 0 { MINUTERIE.with(|m| unsafe { SetWaitableTimer(*m, &reste, 0, None, None, false).unwrap(); WaitForSingleObject(*m, INFINITE); }) }
}

fn priorite(p: THREAD_PRIORITY) { unsafe { let _ = SetThreadPriority(GetCurrentThread(), p); } }

/// Secondes de processeur : ce programme, toute la machine, et sa part au repos.
fn processeur() -> [f64; 3] {
    let [mut a, mut b, mut noyau, mut utilisateur, mut repos, mut noyaux, mut utilisateurs] = [FILETIME::default(); 7];
    unsafe { GetProcessTimes(GetCurrentProcess(), &mut a, &mut b, &mut noyau, &mut utilisateur).unwrap(); GetSystemTimes(Some(&mut repos), Some(&mut noyaux), Some(&mut utilisateurs)).unwrap() };
    let s = |t: FILETIME| ((t.dwHighDateTime as u64) << 32 | t.dwLowDateTime as u64) as f64 / 1e7;
    [s(noyau) + s(utilisateur), s(noyaux) + s(utilisateurs), s(repos)]
}

fn memoire() -> PROCESS_MEMORY_COUNTERS {
    let mut m = PROCESS_MEMORY_COUNTERS::default();
    unsafe { GetProcessMemoryInfo(GetCurrentProcess(), &mut m, size_of_val(&m) as u32).unwrap() };
    m
}

fn main() -> Result<()> {
    unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok()?; MFStartup(MF_VERSION, MFSTARTUP_FULL)?; }
    let a: Vec<String> = std::env::args().skip(1).collect();
    let option = |nom: &str| a.iter().find_map(|x| x.strip_prefix(nom)).map(str::to_string);
    match a.iter().map(String::as_str).collect::<Vec<_>>()[..] {
        ["enregistre", chemin, s, qui, ..] | ["--reel", chemin, s, qui, ..] => {
            let reel = a[0] == "--reel";
            let taille = option("taille=").unwrap_or("2560x1440".into());
            let (l, h) = taille.split_once('x').map(|(l, h)| (l.parse().unwrap(), h.parse().unwrap())).unwrap();
            let demande = Demande { secondes: s.parse().unwrap(), materiel: qui == "materiel", ppm: option("ppm=").map_or(100.0, |p| p.parse().unwrap()), corrige: !a.iter().any(|x| x == "brut"),
                l, h, carte: option("carte=").map_or(0, |c| c.parse().unwrap()), panne: a.iter().any(|x| x == "panne"), micro: a.iter().any(|x| x == "micro") };
            enregistre(chemin, demande, reel)
        }
        ["verifie", chemin, ..] => verifie::verifie(chemin, option("ips=").map_or(IPS, |p| p.parse().unwrap()) as i64, None),
        ["tue", chemin, s, qui] => tue(chemin, s.parse().unwrap(), qui),
        _ => { println!("{}", include_str!("main.rs").lines().take_while(|l| l.starts_with("//!")).map(|l| &l[3..]).collect::<Vec<_>>().join("\n")); Ok(()) }
    }
}

struct Demande { secondes: i64, materiel: bool, ppm: f64, corrige: bool, l: u32, h: u32, carte: u32, panne: bool, micro: bool }

fn enregistre(chemin: &str, q: Demande, reel: bool) -> Result<()> {
    unsafe { SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED) }; // l'ordinateur ne s'endort pas pendant la mesure
    let (device, carte) = dessin::carte(q.carte)?;
    let ecran = if reel { Some(reel::ecran()?) } else { None };
    let (l, h) = match &ecran { Some(e) => { let t = e.Size()?; (t.Width as u32 & !1, t.Height as u32 & !1) } None => (q.l, q.h) };
    let debit = (DEBIT_1440P * (l * h) as f64 / (2560.0 * 1440.0)) as u32;
    let mut f = Fichier::ouvre(chemin, &device, l, h, IPS, debit, q.materiel, q.panne)?;
    let dessin = Arc::new(Dessin::new(&device, l, h)?);
    println!("{l} × {h} à {IPS} images/s, {:.1} Mbit/s ; carte : {carte} ; encodeur : {} ; matériel : {}", debit as f64 / 1e6, f.encodeur, if f.materiel { "oui" } else { "non" });

    let arret = Arc::new(AtomicBool::new(false));
    let recues = Arc::new(AtomicU64::new(0)); // images livrées par la source
    let depart = maintenant() + 10_000_000;
    let heure = move || maintenant() - depart;
    let mut pistes = vec![Arc::new(Piste::new(q.corrige))];
    let mut fils = vec![];
    let _capture = if let Some(ecran) = &ecran {
        if q.micro { pistes.push(Arc::new(Piste::new(q.corrige))); }
        for (i, p) in pistes.iter().enumerate() {
            let (p, arret) = (p.clone(), arret.clone());
            fils.push(std::thread::spawn(move || { priorite(THREAD_PRIORITY_HIGHEST); reel::ecoute(&p, depart, i == 1, &arret) }));
        }
        Some(reel::filme(ecran, &device, dessin.clone(), recues.clone())?)
    } else {
        let (p, arret1, ppm) = (pistes[0].clone(), arret.clone(), q.ppm);
        fils.push(std::thread::spawn(move || { priorite(THREAD_PRIORITY_HIGHEST); son::faux_micro(&p, depart, ppm, &arret1) }));
        let (d, arret2, recues) = (dessin.clone(), arret.clone(), recues.clone());
        fils.push(std::thread::spawn(move || {
            // Décalée d'une demi-période : chaque image a le temps d'arriver avant que l'enregistreur la prenne.
            let demi = 10_000_000 / IPS as i64 / 2;
            let mut k = 0;
            while !arret2.load(Relaxed) {
                attend(depart + k * 10_000_000 / IPS as i64 - demi);
                d.faux_ecran(k as u32, k % (2 * IPS as i64) < 6);
                recues.fetch_add(1, Relaxed);
                k = (k + 1).max((heure() + demi) * IPS as i64 / 10_000_000); // en retard : la source saute des images, comme un vrai écran
            }
        }));
        None
    };

    priorite(THREAD_PRIORITY_ABOVE_NORMAL);
    let (mut mix, mut entendu) = (vec![0.0f32; 9600], 0);
    let mut son = |f: &Fichier, jusque: i64| -> Result<()> {
        while entendu < jusque {
            let bloc = &mut mix[..((jusque - entendu) * 2).min(9600) as usize];
            bloc.fill(0.0);
            for p in &pistes { p.mixe(bloc, entendu); }
            f.ecrit_son(bloc, entendu)?;
            entendu += bloc.len() as i64 / 2;
        }
        Ok(())
    };
    let total = q.secondes * IPS as i64;
    let (mut ecrites, mut abandonnees, mut retard, mut repetees, mut vues) = (0u64, 0u64, 0u64, 0u64, 0);
    let mut durees = Vec::with_capacity(total as usize);
    attend(depart - 100_000);
    let (cpu, t0) = (processeur(), maintenant());
    for n in 0..total {
        let due = n * 10_000_000 / IPS as i64;
        attend(depart + due);
        if heure() - due > 10_000_000 / IPS as i64 { retard += 1; }
        if n % IPS as i64 == 0 { println!("t={} écrites={ecrites} abandonnées={abandonnees}", n / IPS as i64); }
        son(&f, (heure() - MARGE) * CADENCE / 10_000_000)?;
        let r = recues.load(Relaxed);
        if r == vues { repetees += 1; }
        vues = r;
        let Some(i) = f.libre() else { abandonnees += 1; continue };
        dessin.image(f.image(i), reel.then_some(n as u32)); // le vrai écran n'a pas de numéro : on pose le nôtre
        let t = maintenant();
        f.ecrit(i, n)?;
        durees.push((maintenant() - t) as f64 / 1e4);
        ecrites += 1;
    }
    std::thread::sleep(Duration::from_nanos(MARGE as u64 * 100));
    son(&f, total * CADENCE / IPS as i64)?; // le son finit avec l'image
    let (reelle, m, fin) = ((maintenant() - t0) as f64 / 1e7, memoire(), processeur());
    let [moi, tous, repos] = [0, 1, 2].map(|i| fin[i] - cpu[i]);
    arret.store(true, Relaxed);
    for t in fils { t.join().unwrap(); }
    let t = maintenant();
    f.finit()?;
    println!("FIN : {reelle:.1} s, écrites={ecrites} abandonnées={abandonnees} ({:.3} %) en retard={retard} sans image nouvelle={repetees} ; finalisation {} ms", 100.0 * abandonnees as f64 / total as f64, (maintenant() - t) / 10_000);
    durees.sort_by(f64::total_cmp);
    println!("WriteSample p50={:.2} p95={:.2} max={:.1} ms ; processeur={:.2} % du total, machine occupée à {:.0} % ; mémoire={} Mo (pointe {}) ; fichier={} Mo", durees[durees.len() / 2], durees[durees.len() * 95 / 100], durees[durees.len() - 1],
        100.0 * moi / tous, 100.0 * (tous - repos) / tous, m.WorkingSetSize >> 20, m.PeakWorkingSetSize >> 20, std::fs::metadata(chemin).unwrap().len() >> 20);
    for p in &pistes { p.bilan(|d| println!("Son : écart corrigé max {:.2} ms, recalages {}, échantillons arrivés trop tard {}", d.pire / 48.0, d.recalages, d.retard)); }
    Ok(())
}

/// Le fils annonce ses images chaque seconde : la dernière annonce dit ce que le fichier devrait contenir au moins.
fn tue(chemin: &str, secondes: u64, qui: &str) -> Result<()> {
    let mut fils = std::process::Command::new(std::env::current_exe().unwrap()).args(["enregistre", chemin, "36000", qui]).stdout(std::process::Stdio::piped()).spawn().unwrap();
    let mut annonces = 0;
    for ligne in BufReader::new(fils.stdout.take().unwrap()).lines().map_while(|l| l.ok()) {
        let Some(compte) = ligne.strip_prefix("t=") else { println!("{ligne}"); continue };
        let mut mots = compte.split([' ', '=']); // « 12 écrites=720 abandonnées=0 »
        let t: u64 = mots.next().unwrap().parse().unwrap();
        annonces = mots.nth(1).unwrap().parse().unwrap();
        if t >= secondes { fils.kill().unwrap(); fils.wait().unwrap(); break } // TerminateProcess, sur notre propre fils
    }
    println!("Processus tué à {secondes} s, {annonces} images remises à l'encodeur");
    verifie::verifie(chemin, IPS as i64, Some(annonces))
}
