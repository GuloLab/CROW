//! Son ramené sur l'horloge de la vidéo (repris de SoundTrack.cs), et faux périphérique dont l'horloge dérive.
use crate::{attend, maintenant};
use std::f64::consts::TAU;
use std::sync::{Mutex, atomic::{AtomicBool, Ordering::Relaxed}};

pub const CADENCE: i64 = 48000;
const ANNEAU: i64 = CADENCE * 4;
pub const BATTEMENT: i64 = 20_000_000; // un flash et un bip toutes les 2 s, comme P-06
const BIP: i64 = 500_000;

pub struct Piste { dans: Mutex<Dans>, corrige: bool }
pub struct Dans { anneau: Vec<f32>, suivant: f64, ecart: f64, dernier: [f32; 2], mixe: i64, pub retard: u64, pub recalages: u32, pub pire: f64 }

impl Piste {
    /// `corrige` à faux : blocs mis bout à bout sans regarder leur heure. Témoin, pour prouver que l'essai voit la dérive.
    pub fn new(corrige: bool) -> Self {
        Self { corrige, dans: Mutex::new(Dans { anneau: vec![0.0; ANNEAU as usize * 2], suivant: f64::NAN, ecart: 0.0, dernier: [0.0; 2], mixe: 0, retard: 0, recalages: 0, pire: 0.0 }) }
    }

    /// `heure` : rang du premier échantillon dans la vidéo, d'après l'horodatage du bloc ; négatif avant le départ.
    pub fn place(&self, bloc: &[f32], heure: f64, muet: bool) {
        let mut d = self.dans.lock().unwrap();
        let n = bloc.len() / 2;
        if d.suivant.is_nan() || (self.corrige && (heure - d.suivant).abs() > CADENCE as f64 / 20.0) {
            if !d.suivant.is_nan() { d.recalages += 1; }
            (d.suivant, d.ecart, d.dernier) = (heure, 0.0, [0.0; 2]); // plus de 50 ms : un trou, laissé en silence
        } else if self.corrige {
            d.ecart += (heure - d.suivant - d.ecart) * 0.05; // les heures fournies tremblent
            d.pire = d.pire.max(d.ecart.abs());
        }
        let pas = 1.0 / (1.0 + (d.ecart / CADENCE as f64).clamp(-0.002, 0.002)); // rattrapage inaudible
        let longueur = n as f64 / pas;
        let mut k = d.suivant.ceil() as i64;
        while (k as f64) < d.suivant + longueur {
            let x = (k as f64 - d.suivant) * pas;
            let (i, a) = (x as usize, x.fract() as f32);
            if k < d.mixe { if k >= 0 { d.retard += 1; } }
            else if !muet && i < n && k < d.mixe + ANNEAU {
                for c in 0..2 {
                    let avant = if i == 0 { d.dernier[c] } else { bloc[i * 2 - 2 + c] };
                    d.anneau[(k % ANNEAU) as usize * 2 + c] = avant + (bloc[i * 2 + c] - avant) * a;
                }
            }
            k += 1;
        }
        d.dernier = if muet || n == 0 { [0.0; 2] } else { [bloc[n * 2 - 2], bloc[n * 2 - 1]] };
        d.suivant += longueur;
    }

    /// Ajoute au mélange ce qui a été entendu à partir du rang donné. Les rangs se suivent d'un appel à l'autre.
    pub fn mixe(&self, mix: &mut [f32], de: i64) {
        let mut d = self.dans.lock().unwrap();
        for (i, v) in mix.iter_mut().enumerate() {
            let q = ((de + i as i64 / 2) % ANNEAU) as usize * 2 + i % 2;
            *v += std::mem::take(&mut d.anneau[q]);
        }
        d.mixe = de + mix.len() as i64 / 2;
    }

    pub fn bilan<T>(&self, f: impl Fn(&Dans) -> T) -> T { f(&self.dans.lock().unwrap()) }
}

/// Faux périphérique à 48 000 × (1 + ppm / 1 000 000) échantillons par vraie seconde, en blocs de 10 ms. Le bip suit la vraie heure.
struct Micro { cadence: f64, blocs: i64, graine: u32 }
const AVANCE: f64 = 1_000_000.0; // s'ouvre 100 ms avant la vidéo

impl Micro {
    fn new(ppm: f64) -> Self { Self { cadence: CADENCE as f64 * (1.0 + ppm / 1e6), blocs: 0, graine: 1 } }
    fn heure(&self, echantillon: i64) -> f64 { echantillon as f64 * 1e7 / self.cadence - AVANCE }
    /// Bloc suivant, et son horodatage, qui tremble de ± 0,5 ms comme ceux des vrais périphériques.
    fn bloc(&mut self) -> (Vec<f32>, f64) {
        let premier = self.blocs * 480;
        self.blocs += 1;
        self.graine = self.graine.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
        let bloc = (premier..premier + 480).flat_map(|i| {
            let t = self.heure(i);
            let m = t.rem_euclid(BATTEMENT as f64);
            [if t >= 0.0 && m < BIP as f64 { (TAU * 1000.0 * m / 1e7).sin() as f32 * 0.25 } else { 0.0 }; 2]
        }).collect();
        (bloc, self.heure(premier) + (self.graine as f64 / u32::MAX as f64 - 0.5) * 10_000.0)
    }
}

/// Livre les blocs à l'heure où un vrai périphérique les aurait remplis.
pub fn faux_micro(piste: &Piste, depart: i64, ppm: f64, arret: &AtomicBool) {
    let mut micro = Micro::new(ppm);
    while !arret.load(Relaxed) {
        let (bloc, heure) = micro.bloc();
        attend(depart + micro.heure(micro.blocs * 480) as i64 + 50_000);
        piste.place(&bloc, heure * CADENCE as f64 / 1e7, false);
    }
    println!("Faux micro : {} échantillons livrés pour {} attendus à 48 000 par seconde", micro.blocs * 480, ((maintenant() - depart) as f64 + AVANCE) as i64 * CADENCE / 10_000_000);
}

/// Débuts des bips, en millisecondes. `v` : voie de gauche.
pub fn bips(v: impl Iterator<Item = (f64, f32)>) -> Vec<f64> {
    let (mut debuts, mut fort) = (vec![], f64::MIN);
    for (ms, x) in v {
        if x.abs() > 0.05 { if ms - fort > 500.0 { debuts.push(ms); } fort = ms; }
    }
    debuts
}

#[cfg(test)]
mod essais {
    use super::*;

    /// Une heure de son simulée, sans attendre ni encoder : écart du dernier bip à son heure.
    fn derive(ppm: f64, corrige: bool) -> f64 {
        let (piste, mut micro) = (Piste::new(corrige), Micro::new(ppm));
        let (mut de, mut sons) = (0i64, vec![]);
        while de < 3599 * CADENCE {
            let (bloc, heure) = micro.bloc();
            piste.place(&bloc, heure * CADENCE as f64 / 1e7, false);
            let mut mix = [0.0; 960];
            if micro.heure(micro.blocs * 480) < (de + 480) as f64 * 1e7 / CADENCE as f64 + 2_000_000.0 { continue }
            piste.mixe(&mut mix, de);
            sons.extend(mix.iter().step_by(2).enumerate().filter(|(_, x)| x.abs() > 0.05).map(|(i, x)| ((de + i as i64) as f64 / 48.0, *x)));
            de += 480;
        }
        let b = bips(sons.into_iter());
        assert_eq!(b.len(), 1800);
        assert_eq!(piste.bilan(|d| d.recalages), 0);
        *b.last().unwrap() - 3598_000.0
    }

    #[test]
    fn clock_drift_is_corrected_over_one_hour() {
        for ppm in [0.0, 33.0, 100.0, -100.0, 1000.0] { let e = derive(ppm, true); println!("{ppm} ppm : {e:.2} ms"); assert!(e.abs() < 30.0, "{ppm} ppm : {e} ms"); }
    }

    #[test]
    fn drift_shows_without_correction() { let e = derive(100.0, false); assert!((e - 360.0).abs() < 5.0, "{e} ms"); }
}
