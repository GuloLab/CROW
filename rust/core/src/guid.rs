use std::{fmt, hash::{BuildHasher, RandomState}, str::FromStr};

/// Identifiant d'annotation, de groupe ou de guide.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct Guid(pub u128);

impl Guid {
    /// Tiré au sort (version 4). Les clés de `RandomState` viennent du système : assez pour ne pas se répéter, pas pour un secret.
    pub fn new() -> Guid {
        let half = || RandomState::new().hash_one(0u8) as u128;
        let mixed = half() << 64 | RandomState::new().hash_one(1u8) as u128;
        Guid(mixed & !(0xF << 76) & !(0x3 << 62) | 0x4 << 76 | 0x2 << 62)
    }
}
impl fmt::Display for Guid {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let n = self.0;
        write!(f, "{:08x}-{:04x}-{:04x}-{:04x}-{:012x}", n >> 96, n >> 80 & 0xFFFF, n >> 64 & 0xFFFF, n >> 48 & 0xFFFF, n & 0xFFFF_FFFF_FFFF)
    }
}
impl FromStr for Guid {
    type Err = ();
    /// Forme à tirets seulement, comme le C#.
    fn from_str(s: &str) -> Result<Guid, ()> {
        let b = s.as_bytes();
        if b.len() != 36 || ![8, 13, 18, 23].iter().all(|i| b[*i] == b'-') || b.iter().filter(|c| c.is_ascii_hexdigit()).count() != 32 { return Err(()); }
        u128::from_str_radix(&s.replace('-', ""), 16).map(Guid).map_err(|_| ())
    }
}
impl serde::Serialize for Guid { fn serialize<S: serde::Serializer>(&self, s: S) -> Result<S::Ok, S::Error> { s.collect_str(self) } }
impl<'de> serde::Deserialize<'de> for Guid {
    fn deserialize<D: serde::Deserializer<'de>>(d: D) -> Result<Self, D::Error> { <std::borrow::Cow<'de, str>>::deserialize(d)?.parse().map_err(|()| serde::de::Error::custom("identifiant")) }
}
