//! Relecture par le Source Reader : numéros, couleurs, durée, écart entre flashs et bips.
use crate::{fichier::{attributs, type_son}, son::{BATTEMENT, CADENCE, bips}};
use windows::Win32::Media::MediaFoundation::*;
use windows::core::*;

const IMAGE: u32 = MF_SOURCE_READER_FIRST_VIDEO_STREAM.0 as u32;
const SON: u32 = MF_SOURCE_READER_FIRST_AUDIO_STREAM.0 as u32;
const TOUT: u32 = MF_SOURCE_READER_ALL_STREAMS.0 as u32;

/// Décode une piste et rend chaque échantillon : octets, heure, durée, et taille codée de l'image.
fn lis(lecteur: &IMFSourceReader, piste: u32, mut f: impl FnMut(&[u8], i64, i64, (usize, usize))) -> Result<()> {
    let mut taille = (0, 0);
    unsafe {
        loop {
            let (mut etat, mut heure, mut s) = (0, 0, None);
            lecteur.ReadSample(piste, 0, None, Some(&mut etat), Some(&mut heure), Some(&mut s))?;
            if piste == IMAGE && (taille.0 == 0 || etat & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED.0 as u32 != 0) {
                let t = lecteur.GetCurrentMediaType(piste)?.GetUINT64(&MF_MT_FRAME_SIZE)?;
                taille = ((t >> 32) as usize, t as u32 as usize);
            }
            if let Some(s) = s {
                let tampon = s.ConvertToContiguousBuffer()?;
                let (mut p, mut n) = (std::ptr::null_mut(), 0);
                tampon.Lock(&mut p, None, Some(&mut n))?;
                f(std::slice::from_raw_parts(p, n as usize), heure, s.GetSampleDuration().unwrap_or(0), taille);
                tampon.Unlock()?;
            }
            if etat & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0 { return Ok(()) }
        }
    }
}

fn ouvre(chemin: &str, piste: u32, t: &IMFMediaType) -> Result<IMFSourceReader> {
    unsafe {
        let l = MFCreateSourceReaderFromURL(&HSTRING::from(chemin), &attributs()?)?;
        l.SetStreamSelection(TOUT, false)?;
        l.SetStreamSelection(piste, true)?;
        l.SetCurrentMediaType(piste, None, t)?;
        Ok(l)
    }
}

/// `annonces` : images remises à l'encodeur avant l'arrêt brutal.
pub fn verifie(chemin: &str, ips: i64, annonces: Option<i64>) -> Result<()> {
    let nv12 = unsafe { let t = MFCreateMediaType()?; t.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?; t.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12)?; t };
    let lecteur = match ouvre(chemin, IMAGE, &nv12) { Ok(l) => l, Err(e) => { println!("ILLISIBLE : {e}"); return Err(e) } };
    let annoncee = unsafe { lecteur.GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE.0 as u32, &MF_PD_DURATION).map_or(0, |v| v.Anonymous.Anonymous.Anonymous.uhVal) };
    let natif = unsafe { lecteur.GetNativeMediaType(IMAGE, 0)? };
    let dit = |cle| unsafe { natif.GetUINT32(cle).map_or("?".into(), |v| v.to_string()) };
    println!("Dit par le fichier : matrice {} (1 = BT.709), plage {} (2 = 16 à 235)", dit(&MF_MT_YUV_MATRIX), dit(&MF_MT_VIDEO_NOMINAL_RANGE));

    let (mut lues, mut premier, mut avant, mut doublons, mut manques, mut desordre, mut ailleurs, mut decalees) = (0i64, -1i64, -1i64, 0i64, 0i64, 0i64, 0i64, 0i64);
    let (mut infideles, mut pire) = (vec![], (0.0, 0, 0)); // images à plus de 8 niveaux, puis la pire : écart, rang, carré
    let (mut fin, mut trou, mut ecart_couleur, mut flashs, mut allume, mut mauvais) = (0i64, 0i64, [0f64; 3], vec![], false, vec![]);
    lis(&lecteur, IMAGE, |o, heure, duree, (l, h)| {
        let y = |x: usize, y: usize| o[y * l + x] as i64;
        // Moyenne du centre de chaque carré : la compression abîme les bords.
        let n = (0..20).filter(|b| (0..64).map(|i| y(b * 32 + 12 + i % 8, 12 + i / 8)).sum::<i64>() > 64 * 126).map(|b| 1i64 << b).sum::<i64>();
        let rang = (heure * ips + 5_000_000) / 10_000_000;
        if n != rang { ailleurs += 1; if mauvais.len() < 8 { mauvais.push((rang, n)); } }
        if avant >= 0 { if n == avant { doublons += 1 } else if n < avant { desordre += 1 } else { manques += n - avant - 1 } } else { premier = n; }
        if lues > 0 { trou = trou.max(heure - fin); if (heure - fin).abs() > 10_000 { decalees += 1; } }
        (avant, fin, lues) = (n, heure + duree, lues + 1);
        let blanc = y(128, 224) > 126;
        if blanc && !allume { flashs.push(heure as f64 / 1e4); }
        allume = blanc;
        let mut ecart_image = 0f64;
        for (i, [r, v, b]) in [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0], [1.0; 3], [0.0; 3], [128.0 / 255.0; 3]].into_iter().enumerate() {
            let (x, lum) = (i * 64 + 32, 0.2126 * r + 0.7152 * v + 0.0722 * b);
            let uv = l * h + 32 * l + x;
            let vu = [o[64 * l + x], o[uv], o[uv + 1]];
            for (c, du) in [16.0 + 219.0 * lum, 128.0 + 224.0 * (b - lum) / 1.8556, 128.0 + 224.0 * (r - lum) / 1.5748].into_iter().enumerate() {
                let e = (vu[c] as f64 - du).abs();
                (ecart_couleur[c], ecart_image) = (ecart_couleur[c].max(e), ecart_image.max(e));
                if e > pire.0 { pire = (e, rang, i); }
            }
        }
        if ecart_image > 8.0 { infideles.push(rang); }
    })?;
    println!("Image : lues={lues} première={premier} dernière={avant} doublons={doublons} manques={manques} désordre={desordre} numéro ≠ heure={ailleurs} {mauvais:?}");
    println!("        perdues={:.3} % (manques sur attendues) ; durée annoncée {:.3} s, réelle {:.3} s ; plus grand trou {:.1} ms ; images dont l'heure ne suit pas la précédente={decalees}", 100.0 * manques as f64 / (avant + 1).max(1) as f64, annoncee as f64 / 1e7, fin as f64 / 1e7, trou as f64 / 1e4);
    println!("        écart de couleur maximal Y={:.1} Cb={:.1} Cr={:.1}, sur 255 ; images à plus de 8 niveaux={} {:?} ; pire : image {}, carré {}", ecart_couleur[0], ecart_couleur[1], ecart_couleur[2], infideles.len(), &infideles[..infideles.len().min(15)], pire.1, pire.2);
    if let Some(a) = annonces { println!("        perdues à la fin par l'arrêt brutal : {} images au moins", (a - avant - 1).max(0)); }

    let lecteur = ouvre(chemin, SON, &type_son(&MFAudioFormat_PCM, CADENCE as u32 * 4)?)?;
    let (mut voie, mut fin_son, mut debut_son) = (vec![], 0, None);
    lis(&lecteur, SON, |o, heure, duree, _| {
        debut_son.get_or_insert(heure);
        fin_son = heure + duree;
        voie.extend(o.chunks_exact(4).enumerate().map(|(i, e)| (heure as f64 / 1e4 + i as f64 / 48.0, i16::from_le_bytes([e[0], e[1]]) as f32 / 32768.0)).filter(|e| e.1.abs() > 0.05));
    })?;
    let bips = bips(voie.into_iter());
    println!("Son   : de {:.3} à {:.3} s ; {} bips, {} flashs", debut_son.unwrap_or(0) as f64 / 1e7, fin_son as f64 / 1e7, bips.len(), flashs.len());
    // Écart son − image, à chaque battement où les deux existent. Sauf au temps 0 : l'AAC n'a rien avant, et en mange une dizaine de millisecondes.
    let paires: Vec<(f64, f64)> = bips.iter().filter(|b| **b > 1000.0).filter_map(|b| flashs.iter().map(|f| b - f).min_by(|a, b| a.abs().total_cmp(&b.abs())).filter(|e| e.abs() < BATTEMENT as f64 / 4e4).map(|e| (b / 6e4, e))).collect();
    if paires.len() < 3 { return Ok(()) }
    let n = paires.len() as f64;
    let (mt, me) = (paires.iter().map(|p| p.0).sum::<f64>() / n, paires.iter().map(|p| p.1).sum::<f64>() / n);
    let pente = paires.iter().map(|p| (p.0 - mt) * (p.1 - me)).sum::<f64>() / paires.iter().map(|p| (p.0 - mt).powi(2)).sum::<f64>();
    let (min, max) = paires.iter().fold((f64::MAX, f64::MIN), |(a, b), p| (a.min(p.1), b.max(p.1)));
    for t in paires.chunks(paires.len().div_ceil(10)) { println!("        {:5.1} à {:5.1} min : son − image {:+.2} ms en moyenne ({} paires)", t[0].0, t[t.len() - 1].0, t.iter().map(|p| p.1).sum::<f64>() / t.len() as f64, t.len()); }
    println!("DÉRIVE son/image : moyenne {me:+.2} ms, de {min:+.2} à {max:+.2} ; pente {:+.3} ms en {:.1} min, soit {:+.2} ms extrapolés à 60 min", pente * (paires[paires.len() - 1].0 - paires[0].0), paires[paires.len() - 1].0 - paires[0].0, pente * 60.0);
    Ok(())
}
