//! Données sensibles dans un texte lu à l'écran (WRT-24). Une aide, jamais une garantie : un texte mal lu n'est pas reconnu.
mod pattern;

use crate::{Rect, geom::pt, shots::TextWord};
use pattern::Pattern;
use std::sync::LazyLock;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub enum SensitiveKind { Email, Phone, Card, Iban, SocialNumber, Address, Secret }

/// Pixels ajoutés autour des mots.
const AROUND: f64 = 3.0;

/// `lines` : mots d'une image et leur place, ligne par ligne. Une zone par donnée, en pixels de cette image.
pub fn find(lines: &[Vec<TextWord>]) -> Vec<(SensitiveKind, Rect)> {
    let mut found = vec![];
    for words in rows(lines) {
        let (mut text, mut places) = (vec![], vec![]);
        for word in words {
            if !text.is_empty() { text.push(' '); }
            let start = text.len();
            text.extend(word.text.chars());
            places.push((start, text.len(), word.place));
        }
        for (kind, from, length) in in_line(&text) {
            let place = places.iter().filter(|(start, end, _)| *start < from + length && *end > from).fold(Rect::EMPTY, |all, (_, _, place)| all.union(*place)).inflated(AROUND, AROUND); // le mot entier
            if !place.is_empty() { found.push((kind, Rect::between(pt(place.left().floor(), place.top().floor()), pt(place.right().ceil(), place.bottom().ceil())))); }
        }
    }
    found
}

/// Windows lit souvent à part un libellé et sa valeur : les remet sur la même ligne, de gauche à droite.
fn rows(lines: &[Vec<TextWord>]) -> Vec<Vec<&TextWord>> {
    let mut rows: Vec<(f64, f64, Vec<&TextWord>)> = vec![];
    for line in lines.iter().filter(|l| !l.is_empty()) {
        let middle = line.iter().map(|w| w.place.y + w.place.height / 2.0).sum::<f64>() / line.len() as f64;
        let height = line.iter().map(|w| w.place.height).fold(f64::MIN, f64::max);
        match rows.iter_mut().find(|r| (r.0 - middle).abs() < r.1.min(height) / 2.0) { Some(row) => row.2.extend(line), None => rows.push((middle, height, line.iter().collect())) }
    }
    rows.into_iter().map(|(_, _, mut words)| { words.sort_by(|a, b| a.place.x.total_cmp(&b.place.x)); words }).collect()
}

macro_rules! patterns { ($($name:ident = $source:literal;)*) => { $(static $name: LazyLock<Pattern> = LazyLock::new(|| Pattern::new($source));)* } }
patterns! {
    EMAIL = r"[\p{L}\d._%+-]+\s?@\s?[\p{L}\d-]+(\s?\.\s?[\p{L}\d-]+)*\s?\.\s?\p{L}{2,}";
    TOKEN = r"\b(sk-[\w-]{16,}|gh[pousr]_\w{20,}|github_pat_\w{20,}|glpat-[\w-]{16,}|xox[abprs]-[\w-]{10,}|AKIA[A-Z\d]{16}|AIza[\w-]{30,}|eyJ[\w-]{8,}\.[\w-]+\.?[\w-]*)";
    PASSWORD = r"(?i)\b(mots? de passe|password|passwd|pwd|passphrase|code secret|cl[ée] (api|secr[èe]te|priv[ée]e)|api[ _-]?key|secret|token|jeton)\s*[:=]\s*(?<x>\S.*)$";
    IBAN = r"\b[A-Z]{2}\d{2}(\s?[A-Z\d]{2,4}){3,8}\b";
    CARD = r"(?<![\d.,])\d(?:[ -]?\d){12,18}(?![\d])";
    FOUR_BY_FOUR = r"(?<![\d.,-])\d{4}([ -])\d{4}\1\d{4}\1\d{4}(?![\d-])";
    BY_FOUR = r"^[A-Z]{2}\d{2}( [A-Z\d]{4}){3,7}( [A-Z\d]{1,3})?$";
    LIKE_NUMBERS = r"(?<![\p{L}\d])[\dOoIl|]+(?![\p{L}\d])";
    SOCIAL_NUMBER = r"\b[12]\s?\d{2}\s?[01]\d\s?(\d{2}|2[AB])\s?\d{3}\s?\d{3}\s?\d{2}\b";
    PHONE = r"(?<![\d.,])(\+\d{1,3}[ .-]?(\(0\)[ .-]?)?\d([ .-]?\d){7,11}|0[1-9]([ .-]?\d{2}){4})(?![\d])";
    ADDRESS = r"(?<![\d.])\d{1,3}(\.\d{1,3}){3}(?![\d.])";
}

/// Le même texte, où les lettres lues à la place de chiffres le redeviennent : « OO » pour « 00 ». Les chiffres des autres écritures deviennent ceux que les contrôles savent lire.
fn numbers(line: &[char]) -> Vec<char> {
    // Zéros arabe, persan, devanagari, bengali, thaï et pleine largeur.
    let digit = |c: char| [0x660, 0x6F0, 0x966, 0x9E6, 0xE50, 0xFF10].iter().find_map(|zero| char::from_digit((c as u32).checked_sub(*zero)?, 10)).unwrap_or(c);
    let mut all: Vec<char> = line.iter().map(|c| digit(*c)).collect();
    for (from, to) in LIKE_NUMBERS.matches(&all.clone()) {
        if to - from > 1 || all[from].is_ascii_digit() { for c in &mut all[from..to] { *c = match *c { 'O' | 'o' => '0', 'l' | 'I' | '|' => '1', c => c }; } }
    }
    all
}

/// Données d'une ligne : genre, premier caractère et longueur. Les plus précises d'abord : ce qu'elles prennent n'est plus cherché.
fn in_line(line: &[char]) -> Vec<(SensitiveKind, usize, usize)> {
    let digits = numbers(line);
    let mut found: Vec<(SensitiveKind, usize, usize)> = vec![];
    let mut look = |kind, shape: &Pattern, text: &[char], valid: &dyn Fn(&[char]) -> bool, shorten: bool| for (from, mut to) in shape.matches(text) {
        while to > from && !valid(&text[from..to]) { to = if shorten { text[from..to].iter().rposition(|c| *c == ' ').map_or(from, |space| from + space) } else { from }; } // le mot d'à côté, pris avec : « … 189 BIC »
        if to > from && !found.iter().any(|f| f.1 < to && from < f.1 + f.2) { found.push((kind, from, to - from)); }
    };
    let any = |_: &[char]| true;
    look(SensitiveKind::Email, &EMAIL, line, &any, false);
    look(SensitiveKind::Secret, &TOKEN, line, &any, false);
    look(SensitiveKind::Secret, &PASSWORD, line, &any, false);
    look(SensitiveKind::Iban, &IBAN, line, &is_iban, false);
    look(SensitiveKind::Iban, &IBAN, &digits, &|i| is_iban(i) || !BY_FOUR.matches(i).is_empty(), true); // un chiffre mal lu suffit à fausser la clé
    look(SensitiveKind::SocialNumber, &SOCIAL_NUMBER, &digits, &is_social_number, false);
    look(SensitiveKind::Card, &CARD, &digits, &is_card, false);
    look(SensitiveKind::Card, &FOUR_BY_FOUR, &digits, &any, false); // de même
    look(SensitiveKind::Phone, &PHONE, &digits, &any, false);
    look(SensitiveKind::Address, &ADDRESS, &digits, &is_address, false);
    found
}

fn digits_of(text: &[char]) -> Vec<u32> { text.iter().filter_map(|c| c.to_digit(10)).collect() }

fn is_address(text: &[char]) -> bool { text.split(|c| *c == '.').all(|n| digits_of(n).iter().fold(0, |n, d| n * 10 + d) < 256) } // en chiffres d'une autre écriture, caché dans le doute

/// Clé de Luhn, commune à toutes les cartes.
fn is_card(text: &[char]) -> bool {
    let digits = digits_of(text);
    let sum: u32 = digits.iter().rev().enumerate().map(|(i, d)| d * (i as u32 % 2 + 1)).map(|n| if n > 9 { n - 9 } else { n }).sum();
    (13..=19).contains(&digits.len()) && digits.iter().any(|d| *d != digits[0]) && sum.is_multiple_of(10)
}

fn is_iban(text: &[char]) -> bool {
    let iban: Vec<u32> = text.iter().filter(|c| c.is_ascii_alphanumeric()).filter_map(|c| c.to_digit(36)).collect(); // A vaut 10, Z vaut 35
    (15..=34).contains(&iban.len()) && iban[4..].iter().chain(&iban[..4]).fold(0, |rest, v| (rest * if *v > 9 { 100 } else { 10 } + v) % 97) == 1
}

/// Numéro de sécurité sociale français, avec sa clé.
fn is_social_number(text: &[char]) -> bool {
    let n: String = text.iter().filter(|c| c.is_ascii_alphanumeric()).collect::<String>().to_uppercase().replace("2A", "19").replace("2B", "18");
    n.len() == 15 && n[..13].parse::<u64>().ok().zip(n[13..].parse::<u64>().ok()).is_some_and(|(number, key)| 97 - number % 97 == key)
}

#[cfg(test)]
mod tests {
    use super::{SensitiveKind::*, *};

    fn seen(line: &str) -> Vec<(SensitiveKind, String)> {
        let line: Vec<char> = line.chars().collect();
        in_line(&line).into_iter().map(|(kind, from, length)| (kind, line[from..from + length].iter().collect())).collect()
    }

    #[test]
    fn sensitive_text_is_recognised() {
        for (line, kind, expected) in [
            ("Écrire à jean.dupont@exemple.fr demain", Email, "jean.dupont@exemple.fr"),
            ("jean @ exemple . fr", Email, "jean @ exemple . fr"), // lu avec des espaces
            ("Tél. 06 12 34 56 78", Phone, "06 12 34 56 78"),
            ("Tél. 07 7O OO 1l 02", Phone, "07 7O OO 1l 02"), // lettres lues pour des chiffres
            ("4970 1012 3456 7892", Card, "4970 1012 3456 7892"), // un chiffre mal lu
            ("Tél. +33 6 12 34 56 78", Phone, "+33 6 12 34 56 78"),
            ("+33 (0) 6.12.34.56.78", Phone, "+33 (0) 6.12.34.56.78"),
            ("Carte 4111 1111 1111 1111 exp 12/30", Card, "4111 1111 1111 1111"),
            ("FR14 2004 1010 0505 0001 3M02 606", Iban, "FR14 2004 1010 0505 0001 3M02 606"),
            ("IBAN FR76 3000 6000 0112 3456 7890 189 BIC AGRIFRPP", Iban, "FR76 3000 6000 0112 3456 7890 189"), // le mot d'à côté
            ("DE89 3704 0044 0532 0130 00 EUR", Iban, "DE89 3704 0044 0532 0130 00"),
            ("FR14 2004 1010 0505 0001 3M02 607", Iban, "FR14 2004 1010 0505 0001 3M02 607"), // un chiffre mal lu
            ("N° 2 55 08 14 168 025 38", SocialNumber, "2 55 08 14 168 025 38"),
            ("Serveur 192.168.1.20 en ligne", Address, "192.168.1.20"),
            ("الخادم ١٩٢.١٦٨.١.٢٠", Address, "١٩٢.١٦٨.١.٢٠"),
            ("Mot de passe : Corbeau!42 noir", Secret, "Corbeau!42 noir"),
            ("CLÉ PRIVÉE = abc", Secret, "abc"),
            ("ghp_abcdefghijklmnopqrstuvwxyz0123", Secret, "ghp_abcdefghijklmnopqrstuvwxyz0123"),
        ] { assert_eq!(seen(line), [(kind, expected.to_string())], "{line}"); }
    }

    #[test]
    fn ordinary_text_is_left_alone() {
        for line in ["Version 10.0.26300.1 du 20/12/2026 à 14:05", "Commande 4111111111111112", "Total 1 234 567,89 € pour 12 articles", "999.999.1.1 et 1.2.3", "Changer le mot de passe", "1111 1111-1111 1111", ""] { assert_eq!(seen(line), [], "{line}"); }
    }

    #[test]
    fn a_label_and_its_value_read_apart_are_one_line() {
        let word = |text: &str, x, y, width| TextWord { text: text.into(), place: Rect::new(x, y, width, 12.0) };
        let lines = [vec![word("Corbeau42", 300.0, 11.0, 80.0)], vec![word("Mot", 0.0, 10.0, 30.0), word("de", 35.0, 10.0, 20.0), word("passe", 60.0, 10.0, 40.0), word(":", 102.0, 10.0, 3.0)], vec![word("Suite", 0.0, 40.0, 40.0)]];
        assert_eq!(find(&lines), [(Secret, Rect::between(pt(297.0, 8.0), pt(383.0, 26.0)))]);
        let lines = [vec![word("Écrire", 0.0, 10.0, 50.0), word("a.b@c.fr", 60.4, 10.0, 70.0), word("demain", 140.0, 10.0, 50.0)]];
        assert_eq!(find(&lines), [(Email, Rect::between(pt(57.0, 7.0), pt(134.0, 25.0)))]); // les mots entiers, et eux seuls
    }

    #[test]
    fn a_hostile_line_is_read_in_no_time() {
        let start = std::time::Instant::now();
        for piece in ["a.", "1 ", "FR76 ", "06 ", "a@b."] { in_line(&piece.chars().cycle().take(4000).collect::<Vec<_>>()); }
        assert!(start.elapsed().as_secs() < 5, "{:?}", start.elapsed());
    }
}
