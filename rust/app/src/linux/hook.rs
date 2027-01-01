//! État du clavier et de la souris à un instant. X11 prête les touches de CROW sans rien écouter d'autre : voir `hotkeys`.
use super::{is_wayland, surface::lock, x11::{X, keyboard, x}};
use crow_core::hotkey::Key;
use std::{collections::HashMap, sync::Mutex};
use x11rb::protocol::xproto::{ConnectionExt as _, KeyButMask};

/// Ce qui est enfoncé, et où est le pointeur, en pixels des fenêtres.
#[derive(Default)]
pub(super) struct Held { mask: u16, keys: [u8; 32], pub at: (i16, i16) }

impl Held {
    pub fn read(x: &X) -> Held {
        let Some(p) = x.pointer() else { return Held::default() };
        Held { mask: p.mask.into(), at: (p.root_x, p.root_y), keys: x.c.query_keymap().ok().and_then(|k| k.reply().ok()).map_or([0; 32], |k| k.keys) }
    }
    /// `key` : code de Windows, boutons de la souris compris.
    pub fn has(&self, x: &X, key: u8) -> bool {
        let mask = match key { 1 => KeyButMask::BUTTON1, 4 => KeyButMask::BUTTON2, 2 => KeyButMask::BUTTON3, 0x10 => KeyButMask::SHIFT, 0x11 => KeyButMask::CONTROL, 0x12 | 0xA4 => KeyButMask::MOD1, 0x5B | 0x5C => KeyButMask::MOD4, 0xA5 => KeyButMask::MOD5, _ => KeyButMask::default() }; // le dernier : AltGr
        if u16::from(mask) != 0 { return self.mask & u16::from(mask) != 0; }
        static CODES: Mutex<Option<HashMap<u8, Option<u8>>>> = Mutex::new(None); // leur place ne change pas avec la disposition
        let code = *lock(&CODES).get_or_insert_default().entry(key).or_insert_with(|| keyboard(&x.c)?.code_of(Key::from_code(key)?));
        code.is_some_and(|c| self.keys[c as usize >> 3] >> (c & 7) & 1 != 0)
    }
}

/// Cette touche est enfoncée à cet instant, quelle que soit l'application qui a le clavier. Toujours faux sous Wayland, qui ne le dit pas.
pub fn is_down(key: u8) -> bool { x().filter(|_| !is_wayland()).is_some_and(|x| Held::read(x).has(x, key)) }
