//! Explorateur, Corbeille, dossiers, registre, couleurs et horloge de Windows.
use super::{hwnd, text, wide};
use crate::names::TEST;
use crow_core::{Color, log};
use std::{ffi::OsString, os::windows::{ffi::OsStringExt, fs::OpenOptionsExt}, path::{Path, PathBuf}, time::Duration};
use windows::{Win32::{Foundation::*, Graphics::Gdi::*, Storage::FileSystem::{GETFINALPATHNAMEBYHANDLE_FLAGS, GetFinalPathNameByHandleW}, System::{Com::*, Registry::*, SystemInformation::*, Threading::{GetExitCodeProcess, INFINITE, WaitForSingleObject}, Time::*}, UI::{Accessibility::*, Input::KeyboardAndMouse::*, Shell::{Common::COMDLG_FILTERSPEC, *}, WindowsAndMessaging::*}}, core::{GUID, HSTRING, PCWSTR, Result, w}};

/// Ce qu'il faut lancer pour ouvrir CROW.
pub fn program() -> PathBuf { std::env::current_exe().unwrap_or_default() }
/// Aide de `--help`.
pub const HELP: &str = crow_core::strings::COMMAND_HELP;

/// À faire une fois sur le fil d'interface : les boîtes de fichier et la Corbeille en ont besoin.
pub fn start() { unsafe { let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED); } }

fn known(id: &GUID) -> Option<PathBuf> {
    unsafe {
        let path = SHGetKnownFolderPath(id, KF_FLAG_DONT_VERIFY, None).ok()?;
        let found = OsString::from_wide(path.as_wide());
        CoTaskMemFree(Some(path.0 as _));
        Some(found.into())
    }
}
pub fn data_folder() -> PathBuf { known(&FOLDERID_LocalAppData).unwrap_or_default() }
pub fn videos() -> PathBuf { known(&FOLDERID_Videos).unwrap_or_default() }
pub fn pictures() -> PathBuf { known(&FOLDERID_Pictures).unwrap_or_default() }

/// Ouvre un dossier de CROW dans l'Explorateur, créé au besoin. Faux si Windows refuse.
pub fn open_folder(folder: &Path) -> bool { std::fs::create_dir_all(folder).inspect_err(|e| log::error("Dossier", e)).is_ok() && open(&folder.as_os_str().into()) }
pub fn open_page(url: &str) -> bool { url.starts_with("https://") && open(&url.into()) }
/// Code Windows de la touche à cette place du clavier : winit ne donne que la place.
pub fn key_at(scan: u32) -> u8 { unsafe { MapVirtualKeyW(scan, MAPVK_VSC_TO_VK_EX) as u8 } }
/// Ouvre la messagerie. Faux s'il n'y en a aucune.
pub fn write_to(address: &str) -> bool { open(&format!("mailto:{address}").into()) }
fn open(what: &HSTRING) -> bool { TEST.is_some() || unsafe { ShellExecuteW(None, w!("open"), what, None, None, SW_SHOWNORMAL).0 as usize > 32 } }

/// CROW tourne depuis le dossier où l'installeur le remplace.
pub fn is_installed() -> bool {
    std::env::current_exe().ok().zip(known(&FOLDERID_ProgramFiles)).is_some_and(|(exe, programs)| exe.parent().is_some_and(|mine| mine.join("unins000.exe").is_file() && mine.as_os_str().eq_ignore_ascii_case(programs.join("CROW"))))
}
/// Ouvre un fichier que personne ne peut modifier, remplacer ni supprimer d'ici sa fermeture.
pub fn hold(path: &Path) -> std::io::Result<std::fs::File> { std::fs::OpenOptions::new().read(true).share_mode(1).open(path) }
/// Où se trouve vraiment un fichier ouvert, jonctions suivies.
pub fn place_of(file: &std::fs::File) -> std::io::Result<PathBuf> {
    use std::os::windows::io::AsRawHandle;
    let mut name = [0u16; 32768];
    let length = unsafe { GetFinalPathNameByHandleW(HANDLE(file.as_raw_handle()), &mut name, GETFINALPATHNAMEBYHANDLE_FLAGS(0)) } as usize;
    if length == 0 || length >= name.len() { return Err(std::io::Error::last_os_error()); }
    let name = String::from_utf16_lossy(&name[..length]);
    Ok(PathBuf::from(match name.strip_prefix(r"\\?\UNC\") { Some(rest) => format!(r"\\{rest}"), None => name.strip_prefix(r"\\?\").unwrap_or(&name).to_owned() })) // un programme ne se lance pas par « \\?\ »
}
/// L'utilisateur n'a pas donné l'autorisation que Windows demande.
pub const REFUSED: u32 = ERROR_CANCELLED.0;
/// Lance un programme et attend sa fin : son code de sortie, ou l'erreur de Windows. Bloque aussi le temps de la demande d'autorisation.
pub fn run(program: &Path, arguments: &str) -> std::result::Result<u32, u32> {
    if let Some(t) = &*TEST { return std::fs::write(t.join("installeur.txt"), arguments).map(|()| 0).map_err(|_| 0); } // noté, jamais lancé
    let (file, words) = (HSTRING::from(program.as_os_str()), HSTRING::from(arguments));
    let mut asked = SHELLEXECUTEINFOW { cbSize: size_of::<SHELLEXECUTEINFOW>() as u32, fMask: SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI, lpFile: PCWSTR(file.as_ptr()), lpParameters: PCWSTR(words.as_ptr()), nShow: SW_SHOWNORMAL.0, ..Default::default() };
    unsafe {
        let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        let done = ShellExecuteExW(&mut asked).map_err(|_| GetLastError().0);
        CoUninitialize();
        done?;
        let mut code = 0;
        if !asked.hProcess.is_invalid() {
            WaitForSingleObject(asked.hProcess, INFINITE);
            let _ = GetExitCodeProcess(asked.hProcess, &mut code);
            let _ = CloseHandle(asked.hProcess);
        }
        Ok(code)
    }
}

/// Montre un fichier dans son dossier.
pub fn reveal(path: &Path) {
    if TEST.is_some() { return; }
    unsafe {
        let item = ILCreateFromPathW(&HSTRING::from(path.as_os_str()));
        if item.is_null() { log::info("Dossier non ouvert"); return; }
        if let Err(e) = SHOpenFolderAndSelectItems(item, None, 0) { log::error("Dossier non ouvert", &e); }
        ILFree(Some(item));
    }
}

/// Met un fichier à la Corbeille. Faux s'il est toujours là.
pub fn recycle(path: &Path) -> bool {
    if TEST.is_some() { return std::fs::remove_file(path).is_ok(); } // pas dans la Corbeille de l'utilisateur
    let done = (|| -> Result<()> { unsafe {
        let all: IFileOperation = CoCreateInstance(&FileOperation, None, CLSCTX_ALL)?;
        all.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE)?;
        let item: IShellItem = SHCreateItemFromParsingName(&HSTRING::from(path.as_os_str()), None)?;
        all.DeleteItem(&item, None)?;
        all.PerformOperations()
    } })();
    if let Err(e) = done { log::error("Suppression d'une capture", &e); }
    !path.exists()
}

/// Vrai dès que plus aucun programme ne lit ce fichier : le lecteur de vidéo le rend un instant après sa fermeture.
pub fn is_free(path: &Path) -> bool {
    for _ in 0..20 {
        if std::fs::OpenOptions::new().read(true).share_mode(0).open(path).is_ok() { return true; }
        std::thread::sleep(Duration::from_millis(50));
    }
    log::info("Vidéo encore lue");
    false
}

/// Filtres : un nom, puis des extensions comme « *.png;*.jpg ». `None` si l'utilisateur renonce.
pub fn pick_save(owner: isize, name: &str, filters: &[(String, String)], chosen: usize) -> Option<(PathBuf, usize)> {
    if let Some(t) = &*TEST { return Some((t.join(name), chosen)); }
    unsafe {
        let dialog: IFileSaveDialog = CoCreateInstance(&FileSaveDialog, None, CLSCTX_INPROC_SERVER).ok()?;
        prepare(&dialog, filters, chosen)?;
        dialog.SetFileName(&HSTRING::from(name)).ok()?;
        dialog.SetDefaultExtension(w!("")).ok()?;
        dialog.Show(Some(hwnd(owner))).ok()?;
        Some((path_of(&dialog.GetResult().ok()?)?, dialog.GetFileTypeIndex().ok()? as usize - 1))
    }
}
/// `folder` : celui où chercher d'abord, s'il existe.
pub fn pick_open(owner: isize, filters: &[(String, String)], folder: Option<&Path>) -> Option<PathBuf> {
    if let Some(t) = &*TEST { return Some(t.join("ouvrir.png")); }
    unsafe {
        let dialog: IFileOpenDialog = CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER).ok()?;
        prepare(&dialog, filters, 0)?;
        if let Some(from) = folder.and_then(|f| SHCreateItemFromParsingName::<_, _, IShellItem>(&HSTRING::from(f.as_os_str()), None).ok()) { let _ = dialog.SetFolder(&from); }
        dialog.Show(Some(hwnd(owner))).ok()?;
        path_of(&dialog.GetResult().ok()?)
    }
}
/// Comme `pick_open`, pour plusieurs fichiers ; aucun si l'utilisateur renonce.
pub fn pick_many(owner: isize, filters: &[(String, String)]) -> Vec<PathBuf> {
    if let Some(t) = &*TEST { return vec![t.join("ouvrir.png")]; }
    let picked = || unsafe {
        let dialog: IFileOpenDialog = CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER).ok()?;
        prepare(&dialog, filters, 0)?;
        dialog.SetOptions(dialog.GetOptions().ok()? | FOS_ALLOWMULTISELECT).ok()?;
        dialog.Show(Some(hwnd(owner))).ok()?;
        let all = dialog.GetResults().ok()?;
        Some((0..all.GetCount().ok()?).filter_map(|i| path_of(&all.GetItemAt(i).ok()?)).collect())
    };
    picked().unwrap_or_default()
}
unsafe fn prepare(dialog: &IFileDialog, filters: &[(String, String)], chosen: usize) -> Option<()> {
    let kept: Vec<_> = filters.iter().map(|(n, e)| (wide(n), wide(e))).collect();
    let specs: Vec<_> = kept.iter().map(|(n, e)| COMDLG_FILTERSPEC { pszName: PCWSTR(n.as_ptr()), pszSpec: PCWSTR(e.as_ptr()) }).collect();
    unsafe {
        dialog.SetFileTypes(&specs).ok()?;
        dialog.SetFileTypeIndex(chosen as u32 + 1).ok()?;
        dialog.SetOptions(dialog.GetOptions().ok()? | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR).ok()
    }
}
unsafe fn path_of(item: &IShellItem) -> Option<PathBuf> {
    unsafe {
        let name = item.GetDisplayName(SIGDN_FILESYSPATH).ok()?;
        let found = OsString::from_wide(name.as_wide());
        CoTaskMemFree(Some(name.0 as _));
        Some(found.into())
    }
}

const THEMES: PCWSTR = w!(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
fn theme_value(name: PCWSTR) -> Option<u32> {
    let (mut value, mut size) = (0u32, 4);
    unsafe { RegGetValueW(HKEY_CURRENT_USER, THEMES, name, RRF_RT_REG_DWORD, None, Some(&raw mut value as _), Some(&mut size)).is_ok().then_some(value) }
}
pub fn is_dark() -> bool { theme_value(w!("AppsUseLightTheme")) == Some(0) }
pub fn taskbar_is_light() -> bool { theme_value(w!("SystemUsesLightTheme")) == Some(1) }

/// Couleurs d'un thème de contraste choisi dans Windows : fond, texte, sélection, texte sélectionné.
pub fn contrast() -> Option<[Color; 4]> {
    let mut h = HIGHCONTRASTW { cbSize: size_of::<HIGHCONTRASTW>() as u32, ..Default::default() };
    unsafe { SystemParametersInfoW(SPI_GETHIGHCONTRAST, h.cbSize, Some(&raw mut h as _), SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS(0)).ok()?; }
    h.dwFlags.contains(HCF_HIGHCONTRASTON).then(|| [COLOR_WINDOW, COLOR_WINDOWTEXT, COLOR_HIGHLIGHT, COLOR_HIGHLIGHTTEXT].map(|i| { let c = unsafe { GetSysColor(i) }; Color::rgb(c as u8, (c >> 8) as u8, (c >> 16) as u8) }))
}

/// Animations désactivées dans Windows.
pub fn reduces_motion() -> bool {
    let mut on = BOOL(1);
    unsafe { let _ = SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, Some(&raw mut on as _), SYSTEM_PARAMETERS_INFO_UPDATE_FLAGS(0)); }
    !on.as_bool()
}
use windows::core::BOOL;

/// Barre de titre aux couleurs de CROW ; `None` : celles de Windows.
pub fn paint_title(window: isize, caption: Option<Color>, words: Option<Color>, dark: bool) {
    use windows::Win32::Graphics::Dwm::*;
    let c = |c: Option<Color>| c.map_or(0xFFFFFFFFu32, |c| c.r as u32 | (c.g as u32) << 8 | (c.b as u32) << 16);
    super::set_dwm(window, DWMWA_CAPTION_COLOR, c(caption));
    super::set_dwm(window, DWMWA_TEXT_COLOR, c(words));
    super::set_dwm(window, DWMWA_USE_IMMERSIVE_DARK_MODE, BOOL::from(dark));
}

/// Nom d'une touche dans la langue du clavier.
pub fn key_name(code: u32) -> Option<String> {
    unsafe {
        let scan = MapVirtualKeyW(code, MAPVK_VK_TO_VSC_EX);
        let mut name = [0u16; 64];
        let length = GetKeyNameTextW(((scan & 0xFF) << 16 | if scan > 0xFF { 1 << 24 } else { 0 }) as i32, &mut name);
        (length > 0).then(|| text(&name))
    }
}

/// Écart avec l'heure universelle, en minutes, à cet instant : il change avec l'heure d'été.
pub fn local_offset(unix: i64) -> i32 {
    let ticks = ((unix + 11_644_473_600) * 10_000_000) as u64;
    let utc = FILETIME { dwLowDateTime: ticks as u32, dwHighDateTime: (ticks >> 32) as u32 };
    let (mut from, mut to, mut local) = (SYSTEMTIME::default(), SYSTEMTIME::default(), FILETIME::default());
    unsafe {
        if FileTimeToSystemTime(&utc, &mut from).is_err() || SystemTimeToTzSpecificLocalTime(None, &from, &mut to).is_err() || SystemTimeToFileTime(&to, &mut local).is_err() { return 0; }
    }
    (((((local.dwHighDateTime as u64) << 32 | local.dwLowDateTime as u64) as i64) - ticks as i64) / 600_000_000) as i32
}

/// 10, 0 et 26300, pour le journal.
pub fn version() -> [i64; 3] {
    let mut v = OSVERSIONINFOW { dwOSVersionInfoSize: size_of::<OSVERSIONINFOW>() as u32, ..Default::default() };
    unsafe { let _ = windows::Wdk::System::SystemServices::RtlGetVersion(&mut v); }
    [v.dwMajorVersion, v.dwMinorVersion, v.dwBuildNumber].map(i64::from)
}

/// Message simple, quand plus aucune fenêtre de CROW ne peut se montrer.
pub fn last_words(title: &str, words: &str) { unsafe { MessageBoxW(None, &HSTRING::from(words), &HSTRING::from(title), MB_OK | MB_ICONERROR); } }

/// Lancement à l'ouverture de session, pour cet utilisateur seulement.
pub struct Startup { root: String, name: String }
/// Dit à CROW qu'il est lancé par Windows : il reste alors près de l'horloge, sans ouvrir sa fenêtre.
pub const AT_STARTUP: &str = "--startup";

impl Startup {
    pub fn new() -> Startup { Startup::at(if TEST.is_some() { r"Software\CROW essai" } else { r"Software\Microsoft\Windows\CurrentVersion" }, crate::names::STARTUP) }
    pub fn at(root: &str, name: &str) -> Startup { Startup { root: root.into(), name: name.into() } }
    fn run(&self) -> HSTRING { format!(r"{}\Run", self.root).into() }
    fn approved(&self) -> HSTRING { format!(r"{}\Explorer\StartupApproved\Run", self.root).into() } // choix fait dans le Gestionnaire des tâches
    fn command() -> String { format!("\"{}\" {AT_STARTUP}", program().display()) }

    fn read(key: &HSTRING, name: &str, kind: REG_ROUTINE_FLAGS) -> Option<Vec<u8>> {
        let mut size = 0;
        unsafe {
            RegGetValueW(HKEY_CURRENT_USER, key, &HSTRING::from(name), kind, None, None, Some(&mut size)).ok().ok()?;
            let mut value = vec![0u8; size as usize];
            RegGetValueW(HKEY_CURRENT_USER, key, &HSTRING::from(name), kind, None, Some(value.as_mut_ptr() as _), Some(&mut size)).ok().ok()?;
            value.truncate(size as usize);
            Some(value)
        }
    }

    pub fn enabled(&self) -> bool {
        let disabled = Self::read(&self.approved(), &self.name, RRF_RT_REG_BINARY).is_some_and(|v| v.first().is_some_and(|b| b & 1 != 0)); // impair : désactivé
        let command = Self::read(&self.run(), &self.name, RRF_RT_REG_SZ).map(|v| text(&v.as_chunks::<2>().0.iter().map(|b| u16::from_le_bytes(*b)).collect::<Vec<_>>()));
        !disabled && command.is_some_and(|c| c.to_lowercase() == Self::command().to_lowercase())
    }

    pub fn enable(&self, on: bool) -> Result<()> {
        unsafe {
            let mut key = HKEY::default();
            RegCreateKeyW(HKEY_CURRENT_USER, &self.run(), &mut key).ok()?;
            let name = HSTRING::from(&self.name);
            let done = if on { let v = wide(&Self::command()); RegSetValueExW(key, &name, None, REG_SZ, Some(std::slice::from_raw_parts(v.as_ptr().cast(), v.len() * 2))) } else { RegDeleteValueW(key, &name) };
            let _ = RegCloseKey(key);
            if done != ERROR_FILE_NOT_FOUND { done.ok()?; }
            // Sinon, un ancien refus du Gestionnaire des tâches l'emporterait sur le choix fait ici.
            let _ = RegDeleteKeyValueW(HKEY_CURRENT_USER, &self.approved(), &name);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn startup_is_written_then_removed_and_forgets_a_refusal() {
        let root = format!(r"Software\CROW essais\{}", std::process::id());
        let startup = Startup::at(&root, "CROW essai");
        assert!(!startup.enabled());
        startup.enable(true).unwrap();
        assert!(startup.enabled());
        unsafe { RegSetKeyValueW(HKEY_CURRENT_USER, &startup.approved(), w!("CROW essai"), REG_BINARY.0, Some([3u8].as_ptr() as _), 1).ok().unwrap(); }
        assert!(!startup.enabled(), "refusé dans le Gestionnaire des tâches");
        startup.enable(true).unwrap();
        assert!(startup.enabled());
        startup.enable(false).unwrap();
        startup.enable(false).unwrap();
        assert!(!startup.enabled());
        unsafe { let _ = RegDeleteTreeW(HKEY_CURRENT_USER, &HSTRING::from(root)); }
    }

    #[test]
    fn the_local_clock_follows_daylight_saving() {
        let (winter, summer) = (local_offset(1_735_689_600), local_offset(1_751_328_000)); // 1er janvier et 1er juillet 2025
        assert!(winter.abs() <= 14 * 60 && summer.abs() <= 14 * 60 && (summer - winter).abs() <= 60, "{winter} {summer}");
    }
}
