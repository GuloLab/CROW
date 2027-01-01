//! Une seule instance par session Windows : la seconde transmet sa demande à la première, puis s'arrête.
use super::wide;
use crow_core::log;
use std::{io::{Read, Write}, os::windows::io::FromRawHandle, time::{Duration, Instant}};
use windows::{Win32::{Foundation::*, Security::{Authorization::*, *}, Storage::FileSystem::*, System::{Console::*, Pipes::*, RemoteDesktop::ProcessIdToSessionId, Threading::*}, UI::WindowsAndMessaging::{ASFW_ANY, AllowSetForegroundWindow}}, core::{PCWSTR, PWSTR, Result}};

const MAX_MESSAGE: usize = 32767 * 3;
const PATIENCE: Duration = Duration::from_secs(3);
const TURN: Duration = Duration::from_secs(10); // chacun attend son tour si plusieurs fichiers sont ouverts ensemble

/// Signal partagé entre les instances, et avec l'installeur.
pub struct Event(HANDLE);
unsafe impl Send for Event {} // une poignée d'événement vaut pour tout le processus
unsafe impl Sync for Event {}

impl Event {
    /// Son existence désigne l'instance active. Rend aussi vrai s'il vient d'être créé ; `None` s'il appartient à une instance lancée en administrateur.
    pub fn new(name: &str) -> Option<(Event, bool)> {
        unsafe {
            let event = CreateEventW(None, false, false, PCWSTR(wide(name).as_ptr())).ok()?;
            let first = GetLastError() != ERROR_ALREADY_EXISTS;
            Some((Event(event), first))
        }
    }
    pub fn set(&self) { unsafe { let _ = SetEvent(self.0); } }
    /// Appelle la fonction à chaque signal, sur un fil réservé.
    pub fn listen(self, mut heard: impl FnMut() + Send + 'static) {
        std::thread::spawn(move || { let event = self; while unsafe { WaitForSingleObject(event.0, INFINITE) } == WAIT_OBJECT_0 { heard(); } });
    }
}

/// Les fenêtres de l'instance active pourront passer devant.
pub fn let_others_lead() { unsafe { let _ = AllowSetForegroundWindow(ASFW_ANY); } }

pub fn session() -> u32 { let mut s = 0; unsafe { let _ = ProcessIdToSessionId(GetCurrentProcessId(), &mut s); } s }

fn pipe(name: &str) -> Vec<u16> { wide(&format!(r"\\.\pipe\{name}")) }

/// Réservé au propriétaire du programme : lui seul peut lire et écrire. Lancé en administrateur, ce sont les administrateurs, et non l'utilisateur : ses autres programmes ne lui donnent pas d'ordre.
fn mine() -> Result<(PSECURITY_DESCRIPTOR, String)> {
    unsafe {
        let mut token = HANDLE::default();
        OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token)?;
        let mut size = 0;
        let _ = GetTokenInformation(token, TokenOwner, None, 0, &mut size);
        let mut owner = vec![0u64; (size as usize).div_ceil(8)]; // aligné comme la structure qu'il reçoit
        let known = GetTokenInformation(token, TokenOwner, Some(owner.as_mut_ptr() as _), size, &mut size);
        let _ = CloseHandle(token);
        known?;
        let mut sid = PWSTR::null();
        ConvertSidToStringSidW((*(owner.as_ptr() as *const TOKEN_OWNER)).Owner, &mut sid)?;
        let name = sid.to_string().unwrap_or_default();
        let _ = LocalFree(Some(HLOCAL(sid.0 as _)));
        let mut descriptor = PSECURITY_DESCRIPTOR::default();
        ConvertStringSecurityDescriptorToSecurityDescriptorW(PCWSTR(wide(&format!("O:{name}D:P(A;;GA;;;{name})")).as_ptr()), SDDL_REVISION_1, &mut descriptor, None)?;
        Ok((descriptor, name))
    }
}

/// Transmet un chemin ou un ordre à l'instance active.
pub fn send(name: &str, message: &str) {
    let path = pipe(name);
    let start = Instant::now();
    let opened = loop {
        // Sans droit d'agir en notre nom : le canal pourrait avoir été créé par un autre programme.
        let opened = unsafe { CreateFileW(PCWSTR(path.as_ptr()), FILE_GENERIC_WRITE.0, FILE_SHARE_NONE, None, OPEN_EXISTING, SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, None) };
        match opened {
            Ok(h) => break Ok(h),
            Err(e) if start.elapsed() > TURN => break Err(e),
            Err(_) => { unsafe { let _ = WaitNamedPipeW(PCWSTR(path.as_ptr()), 500); } std::thread::sleep(Duration::from_millis(20)); }
        }
    };
    match opened {
        Ok(h) => {
            let mut file = unsafe { std::fs::File::from_raw_handle(h.0) };
            if is_ours(h) { if let Err(e) = file.write_all(message.as_bytes()) { log::error("Projet non transmis", &e); } } else { log::info("Canal d'un autre utilisateur, projet non transmis"); }
        }
        Err(e) => log::error("Projet non transmis", &e),
    }
}

/// Le canal a bien été créé par cet utilisateur.
fn is_ours(pipe: HANDLE) -> bool {
    let Ok((descriptor, me)) = mine() else { return false };
    unsafe {
        let _ = LocalFree(Some(HLOCAL(descriptor.0)));
        let (mut owner, mut found) = (PSID::default(), PSECURITY_DESCRIPTOR::default());
        if GetSecurityInfo(pipe, SE_KERNEL_OBJECT, OWNER_SECURITY_INFORMATION, Some(&mut owner), None, None, None, Some(&mut found)) != ERROR_SUCCESS { return false; }
        let mut sid = PWSTR::null();
        let same = ConvertSidToStringSidW(owner, &mut sid).is_ok() && sid.to_string().is_ok_and(|s| s == me);
        if !sid.is_null() { let _ = LocalFree(Some(HLOCAL(sid.0 as _))); }
        let _ = LocalFree(Some(HLOCAL(found.0)));
        same
    }
}

/// Reçoit les demandes des autres instances, l'une après l'autre, sur un fil réservé.
pub fn listen(name: &str, open: impl Fn(String) + Send + 'static) {
    let path = pipe(name);
    std::thread::spawn(move || loop {
        match receive(&path) {
            Ok(text) if !text.is_empty() => open(text),
            Ok(_) => {}
            Err(e) => { log::error("Réception d'un projet", &e); std::thread::sleep(PATIENCE); } // nom déjà pris : sans pause, la boucle tournerait à vide
        }
    });
}

fn receive(path: &[u16]) -> std::io::Result<String> {
    unsafe {
        let (descriptor, _) = mine()?;
        let security = SECURITY_ATTRIBUTES { nLength: size_of::<SECURITY_ATTRIBUTES>() as u32, lpSecurityDescriptor: descriptor.0, bInheritHandle: false.into() };
        let h = CreateNamedPipeW(PCWSTR(path.as_ptr()), PIPE_ACCESS_INBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 1, 0, 65536, 0, Some(&security));
        let _ = LocalFree(Some(HLOCAL(descriptor.0)));
        if h.is_invalid() { return Err(std::io::Error::last_os_error()); }
        let mut file = std::fs::File::from_raw_handle(h.0); // le canal se ferme avec lui
        if let Err(e) = ConnectNamedPipe(h, None) && e.code() != ERROR_PIPE_CONNECTED.to_hresult() { return Err(e.into()); }
        // Un client muet ne doit pas bloquer les suivants.
        let raw = h.0 as usize;
        let (done, wait) = std::sync::mpsc::channel::<()>();
        let patience = std::thread::spawn(move || if wait.recv_timeout(PATIENCE).is_err() { let _ = DisconnectNamedPipe(HANDLE(raw as _)); });
        let mut bytes = vec![];
        let read = (&mut file).take(MAX_MESSAGE as u64).read_to_end(&mut bytes);
        let _ = done.send(());
        let _ = patience.join(); // avant que la poignée ne serve à autre chose
        match read { Err(e) if e.raw_os_error() != Some(ERROR_BROKEN_PIPE.0 as i32) => Err(e), _ => Ok(String::from_utf8_lossy(&bytes).into_owned()) }
    }
}

/// Écrit dans la console d'où CROW est lancé, s'il y en a une.
pub fn attach_console() { unsafe { let _ = AttachConsole(ATTACH_PARENT_PROCESS); } }
