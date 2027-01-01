//! Son placé sur l'horloge de la vidéo, sans matériel : blocs fabriqués.
use crow_media::{clock::RecordClock, sound_track::{Mixer, RATE, SoundState, SoundTrack}};

const SECOND: i64 = crow_media::TICKS_PER_SECOND;

/// Débuts de signal à gauche, en secondes, séparés d'au moins un cinquième de seconde.
fn onsets(sound: &[f32], level: f32) -> Vec<f64> {
    let (mut found, mut last) = (vec![], -1.0);
    for (i, pair) in sound.chunks(2).enumerate() {
        if pair[0].abs() > level {
            let at = i as f64 / RATE as f64;
            if at - last > 0.2 { found.push(at); }
            last = at;
        }
    }
    found
}

#[test]
fn pulses_stay_in_step_with_a_drifting_device() {
    const SECONDS: i64 = 60;
    const BLOCK: usize = 480;
    for parts_per_million in [0.0, 33.0, -1000.0, 1000.0] { // 33 : micro de webcam, 120 ms par heure (P-06)
        let rate = RATE as f64 * (1.0 + parts_per_million / 1e6);
        let mut dice = 7u64;
        let mut track = SoundTrack::default();
        let mut heard = vec![0.0f32; (SECONDS * RATE as i64 * 2) as usize];
        let mut block = [0.0f32; BLOCK * 2];
        let mut mixed = 0i64;
        for n in 0.. {
            let time = (n * BLOCK) as f64 / rate - 0.5; // le micro s'ouvre avant la première image
            if time > SECONDS as f64 + 0.3 { break; }
            for i in 0..BLOCK {
                let t = time + i as f64 / rate;
                (block[i * 2], block[i * 2 + 1]) = if t - t.floor() < 0.002 { (0.5, 0.5) } else { (0.0, 0.0) };
            }
            dice ^= dice << 13; dice ^= dice >> 7; dice ^= dice << 17;
            let trembling = (dice % 1000) as f64 / 1000.0 - 0.5;
            if !(time > 20.0 && time < 23.0) { track.place(&block, time * RATE as f64 + trembling * 48.0, false); } // rien à entendre : aucun bloc ; heures à 0,5 ms près
            while ((mixed + 800) as f64 / RATE as f64) < time - 0.2 && (mixed + 800) as usize * 2 <= heard.len() {
                track.mix_into(&mut heard[mixed as usize * 2..][..1600], mixed);
                mixed += 800;
            }
        }
        let pulses = onsets(&heard, 0.25);
        for s in (0..SECONDS - 1).filter(|s| !(20..=23).contains(s)) { assert!(pulses.iter().any(|p| (p - s as f64).abs() < 0.002), "{parts_per_million} : {s} s"); }
        assert!(!pulses.iter().any(|p| *p > 20.5 && *p < 22.9));
        assert_eq!(0, track.late());
    }
}

#[test]
fn sources_add_up_and_late_or_far_samples_are_dropped() {
    let flat = |v: f32| vec![v; 960];
    let (mut a, mut b) = (SoundTrack::default(), SoundTrack::default());
    a.place(&flat(0.25), 0.0, false);
    b.place(&flat(0.5), 0.0, false);
    b.place(&flat(9.0), 480.0, true);
    let mut mix = vec![0.0; 1920];
    a.mix_into(&mut mix, 0);
    b.mix_into(&mut mix, 0);
    assert!((mix[400] - 0.75).abs() < 0.001);
    assert_eq!(0.0, mix[1500]);
    a.place(&flat(1.0), 100.0, false); // déjà mixé
    assert_eq!(480, a.late());
    a.place(&flat(1.0), (960 + 10 * RATE) as f64, false); // trop loin : n'écrase pas ce qui attend
    mix.fill(0.0);
    a.mix_into(&mut mix, 960);
    assert!(mix.iter().all(|v| *v == 0.0));
}

#[test]
fn paused_sound_is_cut_out() {
    let clock = RecordClock::default();
    assert_eq!(None, clock.at(5 * SECOND));
    clock.start(10 * SECOND);
    clock.pause(12 * SECOND);
    clock.pause(13 * SECOND); // sans effet
    assert!(clock.is_paused());
    assert_eq!(2 * SECOND, clock.elapsed(14 * SECOND));
    assert_eq!(None, clock.at(14 * SECOND));
    clock.resume(22 * SECOND);
    clock.pause(23 * SECOND);
    clock.resume(24 * SECOND);
    clock.resume(30 * SECOND);
    assert!(!clock.is_paused());
    assert_eq!([Some(-SECOND), Some(SECOND), Some(2 * SECOND), Some(4 * SECOND)], [9, 11, 22, 25].map(|s| clock.at(s * SECOND)));
    assert_eq!(5 * SECOND, clock.elapsed(26 * SECOND));

    let source = SoundState::new(false);
    let mut block = [0.0f32; 960];
    let mut t = 95 * SECOND / 10;
    while t < 27 * SECOND { // un signal toutes les demi-secondes
        for i in 0..480 {
            let v = if (t + i as i64 * SECOND / RATE as i64) % (SECOND / 2) < SECOND / 500 { 0.5 } else { 0.0 };
            (block[i * 2], block[i * 2 + 1]) = (v, v);
        }
        source.heard(&block, clock.at(t), false);
        t += SECOND / 100;
    }
    let mut heard = vec![];
    let mut mixer = Mixer::default();
    mixer.write(&[source], 4 * RATE as i64, |block, from| { assert_eq!(heard.len() as i64 / 2, from); heard.extend_from_slice(block); Ok(()) }).unwrap(); // la file garde quatre secondes
    let found = onsets(&heard, 0.25);
    assert_eq!(8, found.len());
    for (i, at) in found.iter().enumerate() { assert!((at - i as f64 * 0.5).abs() < 0.001); }
}
