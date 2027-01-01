//! GStreamer, présent sur la plupart des bureaux Linux : il encode, relit, et écoute le son. CROW ne l'embarque pas : il le cherche au moment de s'en servir.
use crate::{lost, options::VideoFormat};
use std::{cell::RefCell, collections::HashMap, ffi::{CStr, CString, c_char, c_int, c_void}, io, mem::transmute, os::unix::ffi::OsStrExt, path::Path, ptr::null_mut, sync::LazyLock};

type Ptr = *mut c_void;

unsafe extern "C" {
    fn dlopen(name: *const c_char, flags: c_int) -> Ptr;
    fn dlsym(library: Ptr, name: *const c_char) -> Ptr;
}

macro_rules! library {
    ($($lib:literal { $(fn $name:ident($($arg:ty),*) $(-> $back:ty)?;)* })*) => {
        /// Fonctions de GStreamer, aux types de ses en-têtes ; les structures ne sont vues que par leur adresse.
        struct Api { $($($name: unsafe extern "C" fn($($arg),*) $(-> $back)?,)*)* }
        impl Api {
            /// `None` si une bibliothèque, ou une fonction, manque.
            fn load() -> Option<Api> {
                Some(Api { $($($name: unsafe { transmute::<Ptr, unsafe extern "C" fn($($arg),*) $(-> $back)?>(find($lib, concat!(stringify!($name), "\0"))?) },)*)* })
            }
        }
    };
}

fn find(library: &'static str, name: &'static str) -> Option<Ptr> {
    const NOW: c_int = 2;
    let found = unsafe {
        let library = dlopen(library.as_ptr().cast(), NOW);
        if library.is_null() { return None; }
        dlsym(library, name.as_ptr().cast())
    };
    (!found.is_null()).then_some(found)
}

library! {
    "libgstreamer-1.0.so.0\0" {
        fn gst_init(Ptr, Ptr);
        fn gst_parse_launch(*const c_char, *mut *mut Error) -> Ptr;
        fn gst_element_factory_find(*const c_char) -> Ptr;
        fn gst_bin_get_by_name(Ptr, *const c_char) -> Ptr;
        fn gst_util_set_object_arg(Ptr, *const c_char, *const c_char);
        fn gst_element_get_bus(Ptr) -> Ptr;
        fn gst_element_set_state(Ptr, c_int) -> c_int;
        fn gst_element_get_state(Ptr, *mut c_int, *mut c_int, u64) -> c_int;
        fn gst_element_get_base_time(Ptr) -> i64;
        fn gst_element_query_position(Ptr, c_int, *mut i64) -> c_int;
        fn gst_element_seek(Ptr, f64, c_int, c_int, c_int, i64, c_int, i64) -> c_int;
        fn gst_system_clock_obtain() -> Ptr;
        fn gst_pipeline_use_clock(Ptr, Ptr);
        fn gst_bus_timed_pop_filtered(Ptr, u64, c_int) -> Ptr;
        fn gst_message_parse_error(Ptr, *mut *mut Error, *mut *mut c_char);
        fn gst_resource_error_quark() -> u32;
        fn gst_object_unref(Ptr);
        fn gst_mini_object_unref(Ptr);
        fn gst_sample_get_buffer(Ptr) -> Ptr;
        fn gst_sample_get_caps(Ptr) -> Ptr;
        fn gst_sample_get_segment(Ptr) -> Ptr;
        fn gst_segment_to_stream_time(Ptr, c_int, i64) -> i64;
        fn gst_caps_get_structure(Ptr, u32) -> Ptr;
        fn gst_structure_get_int(Ptr, *const c_char, *mut c_int) -> c_int;
        fn gst_buffer_new_allocate(Ptr, usize, Ptr) -> Ptr;
        fn gst_buffer_get_size(Ptr) -> usize;
        fn gst_buffer_extract(Ptr, usize, Ptr, usize) -> usize;
        fn gst_buffer_fill(Ptr, usize, *const c_void, usize) -> usize;
    }
    "libgstvideo-1.0.so.0\0" { fn gst_buffer_get_video_meta(Ptr) -> Ptr; }
    "libgstapp-1.0.so.0\0" {
        fn gst_app_sink_try_pull_sample(Ptr, u64) -> Ptr;
        fn gst_app_sink_try_pull_preroll(Ptr, u64) -> Ptr;
        fn gst_app_sink_is_eos(Ptr) -> c_int;
        fn gst_app_src_push_buffer(Ptr, Ptr) -> c_int;
        fn gst_app_src_get_current_level_bytes(Ptr) -> u64;
        fn gst_app_src_end_of_stream(Ptr) -> c_int;
    }
    "libglib-2.0.so.0\0" { fn g_error_free(*mut Error); }
}

/// GError.
#[repr(C)]
struct Error { domain: u32, code: c_int, message: *const c_char }

static API: LazyLock<Option<Api>> = LazyLock::new(|| { let api = Api::load()?; unsafe { (api.gst_init)(null_mut(), null_mut()) }; Some(api) });

fn api() -> io::Result<&'static Api> { API.as_ref().ok_or_else(|| io::Error::new(io::ErrorKind::Unsupported, "GStreamer absent.")) }
/// Pour ce qui tient déjà une chaîne : GStreamer est donc là.
fn gst() -> &'static Api { API.as_ref().expect("GStreamer") }

fn words(text: impl Into<Vec<u8>>) -> io::Result<CString> { Ok(CString::new(text)?) }
fn refused(why: impl Into<String>) -> io::Error { io::Error::new(io::ErrorKind::Unsupported, why.into()) }
pub(crate) fn damaged(why: impl Into<String>) -> io::Error { io::Error::new(io::ErrorKind::InvalidData, why.into()) }

/// Image ou son sorti d'une `Chain`.
pub struct Sample(Ptr);

impl Sample {
    fn buffer(&self) -> Ptr { unsafe { (gst().gst_sample_get_buffer)(self.0) } }
    // GstBuffer : 64 octets d'en-tête, la réserve, puis pts, dts et durée.
    fn field(&self, at: usize) -> i64 { unsafe { *self.buffer().cast::<i64>().add(at) } }

    /// En nanosecondes, négatif si l'heure est inconnue. Un fichier peut décaler ses heures : le segment dit où l'on en est de la vidéo.
    pub fn time(&self) -> i64 {
        let t = self.field(9);
        if t < 0 { return t; }
        let real = unsafe { (gst().gst_segment_to_stream_time)((gst().gst_sample_get_segment)(self.0), TIME, t) };
        if real >= 0 { real } else { t }
    }
    pub fn duration(&self) -> i64 { self.field(11) }
    pub fn len(&self) -> usize { unsafe { (gst().gst_buffer_get_size)(self.buffer()) } }
    pub fn is_empty(&self) -> bool { self.len() == 0 }

    /// Taille, cadence… : un entier de la description du format ; 0 s'il n'y est pas.
    pub fn number(&self, field: &CStr) -> i32 {
        let mut value = 0;
        let found = unsafe { (gst().gst_structure_get_int)((gst().gst_caps_get_structure)((gst().gst_sample_get_caps)(self.0), 0), field.as_ptr(), &mut value) };
        if found != 0 { value } else { 0 }
    }
    pub fn size(&self) -> (i32, i32) { (self.number(c"width"), self.number(c"height")) }

    /// En échec s'il y a moins de contenu que n'en annonce le format.
    pub fn copy_to(&self, to: &mut [u8]) -> io::Result<()> { self.extract(0, to) }

    pub fn floats(&self) -> io::Result<Vec<f32>> {
        let mut bytes = vec![0; self.len() / 4 * 4];
        self.copy_to(&mut bytes)?;
        Ok(bytes.as_chunks::<4>().0.iter().map(|b| f32::from_le_bytes(*b)).collect())
    }

    /// Taille d'une image de 32 bits par pixel ; `None` si ce bloc n'en a pas.
    pub fn picture(&self) -> Option<(i32, i32)> {
        let ((w, h), (from, stride)) = (self.size(), self.lines());
        (w > 0 && h > 0 && from >= 0 && stride as i64 >= w as i64 * 4 && from + stride as i64 * (h as i64 - 1) + w as i64 * 4 <= self.len() as i64).then_some((w, h))
    }

    /// `to` : de la taille de `picture`, sans marge ; les lignes du bureau sont parfois plus longues que l'image.
    pub fn copy_picture(&self, to: &mut [u8]) -> io::Result<()> {
        let ((from, stride), wide) = (self.lines(), self.size().0 as usize * 4);
        if stride as usize == wide { return self.extract(from as usize, to); }
        for (y, line) in to.chunks_exact_mut(wide).enumerate() { self.extract(from as usize + y * stride as usize, line)?; }
        Ok(())
    }

    // GstVideoMeta : 48 octets, puis la place et la longueur des lignes de chaque plan.
    fn lines(&self) -> (i64, i32) {
        let about = unsafe { (gst().gst_buffer_get_video_meta)(self.buffer()) };
        if about.is_null() { (0, self.size().0 * 4) } else { unsafe { (*about.cast::<i64>().add(6), *about.cast::<i32>().add(20)) } }
    }

    fn extract(&self, from: usize, to: &mut [u8]) -> io::Result<()> {
        let copied = unsafe { (gst().gst_buffer_extract)(self.buffer(), from, to.as_mut_ptr().cast(), to.len()) };
        if copied == to.len() { Ok(()) } else { Err(damaged("Image plus petite qu'annoncé.")) }
    }
}
impl Drop for Sample { fn drop(&mut self) { unsafe { (gst().gst_mini_object_unref)(self.0) } } }

const TIME: c_int = 3;
const EOS: c_int = 1;
const ERROR: c_int = 2;

/// Une chaîne de GStreamer : des éléments reliés, de la source à la sortie. Tout ce qui vient de l'extérieur, comme un chemin, passe par `set`, jamais par le texte.
pub struct Chain { handle: Ptr, bus: Ptr, elements: RefCell<HashMap<&'static str, Ptr>> }
unsafe impl Send for Chain {} // GStreamer se protège lui-même ; les éléments retenus ne servent qu'au fil qui tient la chaîne

impl Chain {
    /// `text` : écrit comme pour gst-launch-1.0. En échec, `Unsupported`, si un élément manque.
    pub fn new(text: &str) -> io::Result<Chain> {
        let api = api()?;
        let mut error = null_mut();
        let handle = unsafe { (api.gst_parse_launch)(words(text)?.as_ptr(), &mut error) };
        if !error.is_null() {
            let why = reason(error);
            if !handle.is_null() { unsafe { (api.gst_object_unref)(handle) }; }
            return Err(refused(why));
        }
        if handle.is_null() { return Err(refused("Chaîne refusée.")); }
        Ok(Chain { handle, bus: unsafe { (api.gst_element_get_bus)(handle) }, elements: RefCell::default() })
    }

    fn at(&self, name: &'static str) -> Ptr {
        *self.elements.borrow_mut().entry(name).or_insert_with(|| {
            let name = CString::new(name).expect("nom");
            let found = unsafe { (gst().gst_bin_get_by_name)(self.handle, name.as_ptr()) };
            assert!(!found.is_null(), "élément absent de la chaîne");
            found
        })
    }

    pub fn set(self, element: &'static str, property: &CStr, value: &str) -> io::Result<Chain> { self.put(element, property, value)?; Ok(self) }
    pub fn put(&self, element: &'static str, property: &CStr, value: &str) -> io::Result<()> { self.give(element, property, &words(value)?); Ok(()) }
    fn give(&self, element: &'static str, property: &CStr, value: &CStr) { unsafe { (gst().gst_util_set_object_arg)(self.at(element), property.as_ptr(), value.as_ptr()) } }
    /// Fichier lu, ou écrit, par cet élément.
    pub fn file(self, element: &'static str, path: &Path) -> io::Result<Chain> { self.give(element, c"location", &words(path.as_os_str().as_bytes())?); Ok(self) }

    /// Date tout à l'horloge de `super::now`.
    pub fn use_clock(self) -> Chain {
        unsafe {
            let clock = (gst().gst_system_clock_obtain)();
            (gst().gst_pipeline_use_clock)(self.handle, clock);
            (gst().gst_object_unref)(clock);
        }
        self
    }
    /// Heure de `super::now` à laquelle cette chaîne a démarré, mais en nanosecondes.
    pub fn start(&self) -> i64 { unsafe { (gst().gst_element_get_base_time)(self.handle) } }

    pub fn play(&self) -> io::Result<()> { self.go(4) }
    pub fn pause(&self) -> io::Result<()> { self.go(3) }
    pub fn playing(self) -> io::Result<Chain> { self.play()?; Ok(self) }
    fn go(&self, state: c_int) -> io::Result<()> {
        if unsafe { (gst().gst_element_set_state)(self.handle, state) } != 0 { return Ok(()); }
        self.check()?;
        Err(refused("GStreamer refuse de démarrer."))
    }

    /// En échec avec ce qui a arrêté la chaîne, si elle l'est.
    pub fn check(&self) -> io::Result<()> { self.wait(ERROR, 0).map(|_| ()) }
    /// Vrai si tout a été lu, ou écrit. `nanoseconds` : attente au plus ; `None` : sans limite.
    pub fn ended(&self, nanoseconds: Option<u64>) -> io::Result<bool> { self.wait(EOS | ERROR, nanoseconds.unwrap_or(u64::MAX)) }

    fn wait(&self, kinds: c_int, nanoseconds: u64) -> io::Result<bool> {
        unsafe {
            let message = (gst().gst_bus_timed_pop_filtered)(self.bus, nanoseconds, kinds);
            if message.is_null() { return Ok(false); }
            let failed = *message.cast::<c_int>().add(16) == ERROR; // GstMessage : 64 octets d'en-tête, puis son genre
            let mut error = null_mut();
            if failed { (gst().gst_message_parse_error)(message, &mut error, null_mut()); }
            (gst().gst_mini_object_unref)(message);
            if failed { Err(why(error)) } else { Ok(true) }
        }
    }

    /// Attend la suite ; `None` si rien n'est venu à temps, ou s'il n'y a plus rien.
    pub fn pull(&self, sink: &'static str, milliseconds: u64) -> Option<Sample> {
        let s = unsafe { (gst().gst_app_sink_try_pull_sample)(self.at(sink), milliseconds * 1_000_000) };
        (!s.is_null()).then(|| Sample(s))
    }
    /// L'image montrée à l'arrêt, avant de lire ou après un déplacement.
    pub fn pull_still(&self, sink: &'static str, milliseconds: u64) -> Option<Sample> {
        let s = unsafe { (gst().gst_app_sink_try_pull_preroll)(self.at(sink), milliseconds * 1_000_000) };
        (!s.is_null()).then(|| Sample(s))
    }
    pub fn is_done(&self, sink: &'static str) -> bool { unsafe { (gst().gst_app_sink_is_eos)(self.at(sink)) != 0 } }

    /// Ce que reçoit ensuite cette sortie ; `None` à la fin.
    pub fn next(&self, sink: &'static str) -> io::Result<Option<Sample>> {
        loop {
            if let Some(s) = self.pull(sink, 200) { return Ok(Some(s)); }
            self.check()?;
            if self.is_done(sink) { return Ok(None); }
        }
    }

    /// Donne un bloc à une entrée, sans jamais attendre. Heure et durée en nanosecondes.
    pub fn push(&self, source: &'static str, data: &[u8], time: i64, duration: i64) -> io::Result<()> {
        let sent = unsafe {
            let buffer = (gst().gst_buffer_new_allocate)(null_mut(), data.len(), null_mut());
            if buffer.is_null() { return Err(io::ErrorKind::OutOfMemory.into()); }
            (gst().gst_buffer_fill)(buffer, 0, data.as_ptr().cast(), data.len());
            *buffer.cast::<i64>().add(9) = time;
            *buffer.cast::<i64>().add(11) = duration;
            (gst().gst_app_src_push_buffer)(self.at(source), buffer)
        };
        if sent == 0 { return Ok(()); }
        self.check()?;
        Err(io::Error::other("GStreamer s'est arrêté."))
    }
    /// Octets qui attendent encore à cette entrée.
    pub fn waiting(&self, source: &'static str) -> u64 { unsafe { (gst().gst_app_src_get_current_level_bytes)(self.at(source)) } }
    pub fn end(&self, source: &'static str) { unsafe { (gst().gst_app_src_end_of_stream)(self.at(source)) }; }

    /// Va à cet instant exact, et s'arrête à `until`. En nanosecondes ; la chaîne doit être prête.
    pub fn seek(&self, from: i64, until: Option<i64>) {
        const FLUSH_EXACT: c_int = 1 | 2;
        unsafe { (gst().gst_element_seek)(self.handle, 1.0, TIME, FLUSH_EXACT, 1, from, until.is_some() as c_int, until.unwrap_or(-1)) };
    }
    /// Attend que la chaîne ait sa première image.
    pub fn ready(&self, milliseconds: u64) -> bool { unsafe { (gst().gst_element_get_state)(self.handle, null_mut(), null_mut(), milliseconds * 1_000_000) == 1 } }
    /// La même chose, pour un fichier : un contenu illisible est une erreur.
    pub fn prepared(self) -> io::Result<Chain> {
        if !self.ready(10_000) { self.check()?; return Err(damaged("Vidéo illisible.")); }
        Ok(self)
    }
    pub fn position(&self) -> Option<i64> {
        let mut at = 0;
        (unsafe { (gst().gst_element_query_position)(self.handle, TIME, &mut at) } != 0).then_some(at)
    }
}

impl Drop for Chain {
    fn drop(&mut self) {
        unsafe {
            (gst().gst_element_set_state)(self.handle, 1); // à l'arrêt : fichiers et appareils sont rendus
            for e in self.elements.borrow().values() { (gst().gst_object_unref)(*e); }
            (gst().gst_object_unref)(self.bus);
            (gst().gst_object_unref)(self.handle);
        }
    }
}

fn why(error: *mut Error) -> io::Error {
    const NO_SPACE_LEFT: c_int = 14;
    if error.is_null() { return damaged("Erreur de GStreamer."); }
    let full = unsafe { (*error).domain == (gst().gst_resource_error_quark)() && (*error).code == NO_SPACE_LEFT };
    let why = reason(error);
    if full { lost::full() } else { damaged(why) }
}

fn reason(error: *mut Error) -> String {
    unsafe {
        let message = (*error).message;
        let text = if message.is_null() { String::new() } else { CStr::from_ptr(message).to_string_lossy().into_owned() };
        (gst().g_error_free)(error);
        text
    }
}

/// Le premier de ces éléments qui est installé.
pub fn first(names: &[&'static str]) -> Option<&'static str> { names.iter().copied().find(|n| has(n)) }
fn has(name: &str) -> bool {
    let (Ok(api), Ok(name)) = (api(), words(name)) else { return false };
    unsafe {
        let factory = (api.gst_element_factory_find)(name.as_ptr());
        if !factory.is_null() { (api.gst_object_unref)(factory); }
        !factory.is_null()
    }
}

pub(crate) const AAC: [&str; 2] = ["avenc_aac", "voaacenc"];

/// Encodeurs d'un format, à essayer dans l'ordre, et ce qui prépare leur sortie pour le MP4.
pub(crate) struct Encoders { pub hardware: &'static [&'static str], pub software: &'static [&'static str], pub parser: &'static str }
pub(crate) fn encoders(format: VideoFormat) -> Encoders {
    match format {
        VideoFormat::Hevc => Encoders { hardware: &["nvh265enc", "vah265enc"], software: &["x265enc"], parser: "h265parse" },
        VideoFormat::Av1 => Encoders { hardware: &["nvav1enc", "vaav1enc"], software: &["svtav1enc", "av1enc"], parser: "av1parse" },
        _ => Encoders { hardware: &["nvh264enc", "vah264enc"], software: &["x264enc", "openh264enc"], parser: "h264parse" },
    }
}

/// Entre la lecture d'un fichier et ses deux pistes. Elle s'agrandit quand l'une attend l'autre ; des files ordinaires, pleines, se bloqueraient à jamais.
pub(crate) const BOTH: &str = "multiqueue name=both max-size-buffers=20 max-size-bytes=0 max-size-time=0";

/// Ce qu'il faut installer pour filmer ; vide si rien ne manque.
pub fn missing() -> &'static str {
    static MISSING: LazyLock<String> = LazyLock::new(|| {
        if API.is_none() { return "GStreamer".into(); }
        let mut all: Vec<_> = ["appsrc", "videoconvert", "mp4mux", "qtdemux", "h264parse", "aacparse", "pulsesrc"].into_iter().filter(|e| !has(e)).collect();
        let h264 = encoders(VideoFormat::H264);
        if first(h264.hardware).or(first(h264.software)).is_none() { all.push("x264enc"); }
        if first(&AAC).is_none() { all.push("avenc_aac"); }
        all.join(", ")
    });
    &MISSING
}
