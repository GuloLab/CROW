//! Date et heure locales, sans bibliothèque : CROW n'a besoin que de les lire, les écrire, les comparer et les regrouper par jour.
use std::{fmt, str::FromStr, sync::OnceLock, time::{SystemTime, UNIX_EPOCH}};

const TICKS: i64 = 10_000_000; // par seconde, comme DateTime
const DAY: i64 = 86_400;

/// Heure affichée par l'horloge du poste, au dix-millionième de seconde, et son décalage avec l'heure universelle s'il est connu.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct Moment {
    ticks: i64, // depuis le 01/01/1970, heure locale
    offset: Option<i32>, // minutes
}

/// Date inconnue, comme pour le C# : 1er janvier de l'an 1.
impl Default for Moment { fn default() -> Self { Moment::new(1, 1, 1, 0, 0, 0) } }

static OFFSET: OnceLock<fn(i64) -> i32> = OnceLock::new();

impl Moment {
    /// Donne le moyen de connaître l'heure locale, que seul le système sait : minutes à ajouter à l'heure universelle, pour une date en secondes. Sans lui, heure universelle.
    pub fn set_local_offset(offset: fn(i64) -> i32) { let _ = OFFSET.set(offset); }

    pub fn now() -> Moment { SystemTime::now().into() }
    pub fn new(year: i32, month: u32, day: u32, hour: u32, minute: u32, second: u32) -> Moment {
        Moment { ticks: (days(year, month, day) * DAY + (hour * 3600 + minute * 60 + second) as i64) * TICKS, offset: None }
    }
    /// Année, mois, jour.
    pub fn date(&self) -> (i32, u32, u32) { civil(self.ticks.div_euclid(DAY * TICKS)) }
    /// Heure, minute, seconde.
    pub fn time(&self) -> (u32, u32, u32) { let s = self.ticks.rem_euclid(DAY * TICKS) / TICKS; ((s / 3600) as u32, (s / 60 % 60) as u32, (s % 60) as u32) }
    pub fn millis(&self) -> u32 { (self.ticks.rem_euclid(TICKS) / 10_000) as u32 }
    /// Nombre de jours depuis le 01/01/1970 : deux moments du même jour donnent le même.
    pub fn day(&self) -> i64 { self.ticks.div_euclid(DAY * TICKS) }
    /// 0 : lundi.
    pub fn weekday(&self) -> u32 { (self.day() + 3).rem_euclid(7) as u32 }
    /// Secondes depuis le 01/01/1970, heure universelle.
    pub fn unix(&self) -> i64 { self.ticks.div_euclid(TICKS) - self.offset.unwrap_or(0) as i64 * 60 }
    pub fn seconds_since(&self, o: Moment) -> f64 { (self.universal() - o.universal()) as f64 / TICKS as f64 }
    pub fn plus_seconds(&self, s: f64) -> Moment { Moment { ticks: self.ticks + (s * TICKS as f64) as i64, ..*self } }
    fn universal(&self) -> i64 { self.ticks - self.offset.unwrap_or(0) as i64 * 60 * TICKS }
}

impl From<SystemTime> for Moment {
    fn from(t: SystemTime) -> Moment {
        let ticks = match t.duration_since(UNIX_EPOCH) { Ok(d) => d.as_nanos() as i64 / 100, Err(e) => -(e.duration().as_nanos() as i64 / 100) };
        let offset = OFFSET.get().map_or(0, |f| f(ticks.div_euclid(TICKS)));
        Moment { ticks: ticks + offset as i64 * 60 * TICKS, offset: Some(offset) }
    }
}
impl PartialOrd for Moment { fn partial_cmp(&self, o: &Self) -> Option<std::cmp::Ordering> { Some(self.cmp(o)) } }
impl Ord for Moment { fn cmp(&self, o: &Self) -> std::cmp::Ordering { self.universal().cmp(&o.universal()).then(self.ticks.cmp(&o.ticks)).then(self.offset.cmp(&o.offset)) } }

/// ISO 8601, comme System.Text.Json : fraction sans zéro final, décalage s'il est connu.
impl fmt::Display for Moment {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let ((y, m, d), (h, n, s), part) = (self.date(), self.time(), self.ticks.rem_euclid(TICKS));
        write!(f, "{y:04}-{m:02}-{d:02}T{h:02}:{n:02}:{s:02}")?;
        if part != 0 { write!(f, ".{}", format!("{part:07}").trim_end_matches('0'))?; }
        match self.offset { Some(o) => write!(f, "{}{:02}:{:02}", if o < 0 { '-' } else { '+' }, o.abs() / 60, o.abs() % 60), None => Ok(()) }
    }
}
impl FromStr for Moment {
    type Err = ();
    fn from_str(s: &str) -> Result<Moment, ()> {
        let number = |from: usize, len: usize| s.get(from..from + len).filter(|t| t.bytes().all(|b| b.is_ascii_digit())).and_then(|t| t.parse::<u32>().ok()).ok_or(());
        let (y, m, d) = (number(0, 4)?, number(5, 2)?, number(8, 2)?);
        if s.get(4..5) != Some("-") || s.get(7..8) != Some("-") || y == 0 || !(1..=12).contains(&m) || d == 0 || civil(days(y as i32, m, d)) != (y as i32, m, d) { return Err(()); }
        if s.len() == 10 { return Ok(Moment::new(y as i32, m, d, 0, 0, 0)); }
        let (h, n) = (number(11, 2)?, number(14, 2)?);
        if s.get(10..11) != Some("T") || s.get(13..14) != Some(":") || h > 23 || n > 59 { return Err(()); }
        let (sec, mut rest) = if s.get(16..17) == Some(":") { (number(17, 2)?, &s[19..]) } else { (0, &s[16..]) };
        if sec > 59 { return Err(()); }
        let mut moment = Moment::new(y as i32, m, d, h, n, sec);
        if let Some(part) = rest.strip_prefix('.') {
            let long = part.bytes().take_while(u8::is_ascii_digit).count();
            if !(1..=16).contains(&long) { return Err(()); }
            moment.ticks += format!("{:0<7}", &part[..long.min(7)]).parse::<i64>().map_err(|_| ())?;
            rest = &part[long..];
        }
        moment.offset = match rest.as_bytes() {
            [] => None,
            b"Z" => Some(0),
            [sign @ (b'+' | b'-'), _, _, b':', _, _] => {
                let of = |r: &str| r.parse::<u32>().ok().filter(|_| r.bytes().all(|b| b.is_ascii_digit())).ok_or(());
                let (h, m) = (of(&rest[1..3])?, of(&rest[4..6])?);
                if h > 14 || m > 59 { return Err(()); }
                Some((h * 60 + m) as i32 * if *sign == b'-' { -1 } else { 1 })
            }
            _ => return Err(()),
        };
        Ok(moment)
    }
}
impl serde::Serialize for Moment { fn serialize<S: serde::Serializer>(&self, s: S) -> Result<S::Ok, S::Error> { s.collect_str(self) } }
impl<'de> serde::Deserialize<'de> for Moment {
    fn deserialize<D: serde::Deserializer<'de>>(d: D) -> Result<Self, D::Error> { <std::borrow::Cow<'de, str>>::deserialize(d)?.parse().map_err(|()| serde::de::Error::custom("date")) }
}

// Calendrier grégorien, d'après Howard Hinnant (« days_from_civil »).
fn days(y: i32, m: u32, d: u32) -> i64 {
    let y = if m <= 2 { y as i64 - 1 } else { y as i64 };
    let (era, doy) = (y.div_euclid(400), (153 * (if m > 2 { m - 3 } else { m + 9 }) as i64 + 2) / 5 + d as i64 - 1);
    let yoe = y - era * 400;
    era * 146_097 + yoe * 365 + yoe / 4 - yoe / 100 + doy - 719_468
}
fn civil(z: i64) -> (i32, u32, u32) {
    let z = z + 719_468;
    let (era, doe) = (z.div_euclid(146_097), z.rem_euclid(146_097));
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let m = if mp < 10 { mp + 3 } else { mp - 9 } as u32;
    ((yoe + era * 400 + i64::from(m <= 2)) as i32, m, (doy - (153 * mp + 2) / 5 + 1) as u32)
}
