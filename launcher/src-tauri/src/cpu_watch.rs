//! Lightweight background CPU usage sampler for VODKA-PROJECT.
//! Samples per-process kernel + user CPU time over 350 ms using Win32 ToolHelp
//! and GetProcessTimes (no extra crates, no PowerShell spawning).

use serde::Serialize;

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CpuProcess {
    pub pid: u32,
    pub name: String,
    pub cpu_pct: f32,
    pub protected: bool,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct GameModeResult {
    pub closed_count: usize,
    pub apps: Vec<String>,
    /// Apps that still show a window: one may be asking about unsaved work.
    pub left_open: Vec<String>,
}

const GAME_MODE_TARGETS: &[&str] = &[
    "chrome.exe",
    "msedge.exe",
    "firefox.exe",
    "brave.exe",
    "opera.exe",
    "opera_gx.exe",
    "discord.exe",
    "spotify.exe",
    "capcut.exe",
    "epicgameslauncher.exe",
    "obs64.exe",
    "razerappengine.exe",
    "lghub.exe",
    "teams.exe",
    "ms-teams.exe",
];

/// The targets that hold no work of the user's and may only hide in the tray
/// when their window is closed. Only these are ended if they stay.
const SAFE_TO_END: &[&str] = &[
    "discord.exe",
    "spotify.exe",
    "epicgameslauncher.exe",
    "razerappengine.exe",
    "lghub.exe",
];

/// Whether a target that stayed after being asked to close may be ended.
fn may_end(name: &str) -> bool {
    SAFE_TO_END.iter().any(|safe| name.eq_ignore_ascii_case(safe))
}

#[test]
fn only_targets_without_work_to_lose_are_ended() {
    assert!(SAFE_TO_END.iter().all(|safe| GAME_MODE_TARGETS.contains(safe) && !is_protected_name(safe)));
    assert!(may_end("Discord.exe"));
    for keeps_work in ["chrome.exe", "msedge.exe", "firefox.exe", "obs64.exe", "capcut.exe", "ms-teams.exe"] {
        assert!(GAME_MODE_TARGETS.contains(&keeps_work) && !may_end(keeps_work), "{keeps_work}");
    }
}

const PROTECTED: &[&str] = &[
    "system",
    "registry",
    "smss.exe",
    "csrss.exe",
    "wininit.exe",
    "services.exe",
    "lsass.exe",
    "svchost.exe",
    "winlogon.exe",
    "fontdrvhost.exe",
    "dwm.exe",
    "explorer.exe",
    "sihost.exe",
    "ctfmon.exe",
    "taskhostw.exe",
    "runtimebroker.exe",
    "shellexperiencehost.exe",
    "startmenuexperiencehost.exe",
    "searchhost.exe",
    "audiodg.exe",
    "conhost.exe",
    "dllhost.exe",
    "memory compression",
    "nvcontainer.exe",
    "nvdisplay.container.exe",
    "vodka.exe",
    "vodka-launcher.exe",
    "larp-launcher.exe",
    "vodka-loader.exe",
    "msedgewebview2.exe",
    "antigravity.exe",
];

fn is_protected_name(name: &str) -> bool {
    let lower = name.to_ascii_lowercase();
    PROTECTED.iter().any(|&p| p == lower)
}

#[cfg(windows)]
mod win {
    use super::{CpuProcess, is_protected_name};
    use std::{
        collections::{BTreeSet, HashMap, HashSet},
        ffi::OsString,
        fs,
        os::windows::ffi::OsStringExt,
        path::{Path, PathBuf},
        thread,
        time::{Duration, Instant},
    };
    use windows::Win32::{
        Foundation::{CloseHandle, FILETIME, HANDLE, HWND, LPARAM, WPARAM},
        System::{
            Diagnostics::ToolHelp::{
                CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW,
                TH32CS_SNAPPROCESS,
            },
            Threading::{
                ABOVE_NORMAL_PRIORITY_CLASS, GetProcessTimes, OpenProcess,
                PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION, PROCESS_TERMINATE,
                SetPriorityClass, TerminateProcess,
            },
        },
        UI::WindowsAndMessaging::{
            EnumWindows, GW_OWNER, GetWindow, GetWindowThreadProcessId, IsWindowVisible, PostMessageW, WM_CLOSE,
        },
    };
    use windows::core::BOOL;

    struct OwnedHandle(HANDLE);
    impl Drop for OwnedHandle {
        fn drop(&mut self) {
            unsafe {
                let _ = CloseHandle(self.0);
            }
        }
    }

    fn ft_to_100ns(ft: FILETIME) -> u64 {
        ((ft.dwHighDateTime as u64) << 32) | (ft.dwLowDateTime as u64)
    }

    fn sample_cpu_100ns(pid: u32) -> Option<u64> {
        let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }.ok()?;
        let _guard = OwnedHandle(handle);
        let (mut create, mut exit, mut kernel, mut user) = (
            FILETIME::default(),
            FILETIME::default(),
            FILETIME::default(),
            FILETIME::default(),
        );
        unsafe { GetProcessTimes(handle, &mut create, &mut exit, &mut kernel, &mut user) }.ok()?;
        Some(ft_to_100ns(kernel).saturating_add(ft_to_100ns(user)))
    }

    fn list_processes() -> HashMap<u32, (String, u64)> {
        let mut map = HashMap::new();
        let Ok(snap) = (unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) }) else {
            return map;
        };
        let _guard = OwnedHandle(snap);
        let mut entry = PROCESSENTRY32W {
            dwSize: std::mem::size_of::<PROCESSENTRY32W>() as u32,
            ..Default::default()
        };
        if unsafe { Process32FirstW(snap, &mut entry) }.is_ok() {
            loop {
                let pid = entry.th32ProcessID;
                if pid > 4 {
                    let len = entry
                        .szExeFile
                        .iter()
                        .position(|&c| c == 0)
                        .unwrap_or(entry.szExeFile.len());
                    let name = OsString::from_wide(&entry.szExeFile[..len])
                        .to_string_lossy()
                        .into_owned();
                    if let Some(t) = sample_cpu_100ns(pid) {
                        map.insert(pid, (name, t));
                    }
                }
                if unsafe { Process32NextW(snap, &mut entry) }.is_err() {
                    break;
                }
            }
        }
        map
    }

    pub fn top_cpu_processes() -> Vec<CpuProcess> {
        let self_pid = std::process::id();
        let cpus = std::thread::available_parallelism()
            .map(|n| n.get() as f64)
            .unwrap_or(1.0);
        let before = list_processes();
        let t0 = Instant::now();
        thread::sleep(Duration::from_millis(350));
        let elapsed_100ns = (t0.elapsed().as_secs_f64() * 10_000_000.0).max(1.0);

        let mut rows = Vec::new();
        for (pid, (name, prev)) in before {
            if pid == self_pid {
                continue;
            }
            let Some(now) = sample_cpu_100ns(pid) else {
                continue;
            };
            let delta = now.saturating_sub(prev) as f64;
            let pct = ((delta / (elapsed_100ns * cpus)) * 100.0).clamp(0.0, 100.0);
            if pct >= 0.2 {
                rows.push(CpuProcess {
                    pid,
                    protected: is_protected_name(&name),
                    name,
                    cpu_pct: (pct * 10.0).round() as f32 / 10.0,
                });
            }
        }
        rows.sort_by(|a, b| {
            b.cpu_pct
                .partial_cmp(&a.cpu_pct)
                .unwrap_or(std::cmp::Ordering::Equal)
        });
        rows.truncate(8);
        rows
    }

    pub fn close_background_process(pid: u32, expected: &str) -> Result<String, String> {
        if pid <= 4 || pid == std::process::id() {
            return Err("Protected system process".into());
        }
        let procs = list_processes();
        let Some((name, _)) = procs.get(&pid) else {
            return Err("Process already exited".into());
        };
        // Windows reuses process IDs: the one listed may have ended since.
        if !name.eq_ignore_ascii_case(expected) {
            return Err("Process already exited".into());
        }
        if is_protected_name(name) {
            return Err(format!("Refusing to close protected process {name}"));
        }
        let handle = unsafe { OpenProcess(PROCESS_TERMINATE, false, pid) }
            .map_err(|e| format!("Could not open {name}: {e}"))?;
        let _guard = OwnedHandle(handle);
        unsafe { TerminateProcess(handle, 0) }
            .map_err(|e| format!("Could not close {name}: {e}"))?;
        Ok(name.clone())
    }

    /// The processes of `pids` with a visible main window. With `close`, each
    /// of those windows is asked to close, as its X does. Never waits for them.
    fn with_window(pids: &HashSet<u32>, close: bool) -> HashSet<u32> {
        struct Search<'a> {
            pids: &'a HashSet<u32>,
            close: bool,
            found: HashSet<u32>,
        }
        extern "system" fn visit(hwnd: HWND, param: LPARAM) -> BOOL {
            // SAFETY: EnumWindows hands back the live Search below, on this
            // thread only. The handle is queried and posted to, not kept.
            unsafe {
                let search = &mut *(param.0 as *mut Search);
                let mut pid = 0;
                GetWindowThreadProcessId(hwnd, Some(&mut pid));
                if search.pids.contains(&pid)
                    && IsWindowVisible(hwnd).as_bool()
                    && GetWindow(hwnd, GW_OWNER).is_err()
                    && (!search.close || PostMessageW(Some(hwnd), WM_CLOSE, WPARAM(0), LPARAM(0)).is_ok())
                {
                    search.found.insert(pid);
                }
            }
            true.into()
        }
        let mut search = Search { pids, close, found: HashSet::new() };
        // SAFETY: the callback borrows `search` only during this call.
        let _ = unsafe { EnumWindows(Some(visit), LPARAM(&mut search as *mut Search as isize)) };
        search.found
    }

    fn targets() -> HashMap<u32, String> {
        list_processes()
            .into_iter()
            .filter(|(_, (name, _))| {
                !is_protected_name(name) && super::GAME_MODE_TARGETS.iter().any(|t| name.eq_ignore_ascii_case(t))
            })
            .map(|(pid, (name, _))| (pid, name))
            .collect()
    }

    /// How long the apps have to save and leave.
    const CLOSE_GRACE: Duration = Duration::from_secs(3);

    pub fn game_mode_cleanup() -> super::GameModeResult {
        clean_up(targets)
    }

    fn clean_up(targets: impl Fn() -> HashMap<u32, String>) -> super::GameModeResult {
        let before = targets();
        let asked = with_window(&before.keys().copied().collect(), true);
        let until = Instant::now() + CLOSE_GRACE;
        let mut left = before.clone();
        while !before.is_empty() {
            let now = targets();
            left.retain(|pid, name| now.get(pid) == Some(name));
            if !left.keys().any(|pid| asked.contains(pid)) || Instant::now() >= until {
                break;
            }
            thread::sleep(Duration::from_millis(150));
        }
        left.retain(|&pid, name| {
            let ended = super::may_end(name)
                && unsafe { OpenProcess(PROCESS_TERMINATE, false, pid) }.is_ok_and(|handle| {
                    let _guard = OwnedHandle(handle);
                    unsafe { TerminateProcess(handle, 0) }.is_ok()
                });
            !ended
        });
        // An app has several processes: it is open while one shows a window,
        // and then those of it that ended do not make it a closed one.
        let shown = with_window(&left.keys().copied().collect(), false);
        let open: BTreeSet<_> = left.iter().filter(|(pid, _)| shown.contains(pid)).map(|(_, name)| name.clone()).collect();
        let closed: Vec<_> = before
            .iter()
            .filter(|(pid, name)| !left.contains_key(pid) && !open.contains(*name))
            .map(|(_, name)| name.clone())
            .collect();
        super::GameModeResult {
            closed_count: closed.len(),
            apps: closed.into_iter().collect::<BTreeSet<_>>().into_iter().collect(),
            left_open: open.into_iter().collect(),
        }
    }

    pub fn set_process_above_normal(pid: u32) -> bool {
        if pid <= 4 {
            return false;
        }
        let Ok(handle) = (unsafe { OpenProcess(PROCESS_SET_INFORMATION, false, pid) }) else {
            return false;
        };
        let _guard = OwnedHandle(handle);
        unsafe { SetPriorityClass(handle, ABOVE_NORMAL_PRIORITY_CLASS) }.is_ok()
    }

    const HIGH_PERF_GUID: &str = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;

    fn run_powercfg(args: &[&str]) -> Option<String> {
        use std::os::windows::process::CommandExt;
        let out = std::process::Command::new("powercfg")
            .args(args)
            .creation_flags(CREATE_NO_WINDOW)
            .output()
            .ok()?;
        if !out.status.success() {
            return None;
        }
        Some(String::from_utf8_lossy(&out.stdout).into_owned())
    }

    fn extract_guid(text: &str) -> Option<String> {
        // Matches 8-4-4-4-12 hex GUID from `powercfg /getactivescheme` regardless of OS locale.
        for token in text.split_whitespace() {
            let t = token.trim_matches(|c: char| !c.is_ascii_hexdigit() && c != '-');
            let parts: Vec<&str> = t.split('-').collect();
            if parts.len() == 5
                && [8, 4, 4, 4, 12]
                    .iter()
                    .zip(parts.iter())
                    .all(|(&len, p)| p.len() == len && p.bytes().all(|b| b.is_ascii_hexdigit()))
            {
                return Some(t.to_ascii_lowercase());
            }
        }
        None
    }

    /// The plan to go back to, kept on disk while the game runs: a launcher
    /// that is ended or crashes meanwhile restores it the next time it opens.
    fn plan_file(base: &Path) -> PathBuf {
        base.join("power-plan-to-restore.txt")
    }

    fn active_plan() -> Option<String> {
        run_powercfg(&["/getactivescheme"]).and_then(|s| extract_guid(&s))
    }

    /// Restores the plan noted, if any and unless another was chosen since.
    pub fn restore_power_plan(base: &Path) {
        restore_with(base, active_plan, |plan| run_powercfg(&["/setactive", plan]).is_some());
    }

    fn restore_with(base: &Path, get: impl FnOnce() -> Option<String>, set: impl FnOnce(&str) -> bool) {
        let file = plan_file(base);
        let Ok(text) = fs::read_to_string(&file) else { return };
        let chosen_since = || get().is_some_and(|plan| plan != HIGH_PERF_GUID);
        // A file that names no plan is of no use to a later start either.
        if extract_guid(&text).is_none_or(|plan| chosen_since() || set(&plan)) {
            let _ = fs::remove_file(&file);
        }
    }

    pub struct PowerPlanGuard {
        base: PathBuf,
    }

    impl PowerPlanGuard {
        /// `None` leaves the plan as it is: it is High performance already,
        /// or could not be read, noted down or changed.
        pub fn activate(base: &Path) -> Option<Self> {
            Self::activate_with(
                base,
                active_plan,
                || run_powercfg(&["/setactive", HIGH_PERF_GUID]).is_some(),
            )
        }

        fn activate_with(base: &Path, get: impl FnOnce() -> Option<String>, set: impl FnOnce() -> bool) -> Option<Self> {
            let previous = get().filter(|plan| plan != HIGH_PERF_GUID)?;
            fs::write(plan_file(base), previous).ok()?;
            if !set() {
                let _ = fs::remove_file(plan_file(base));
                return None;
            }
            Some(Self { base: base.to_owned() })
        }
    }

    impl Drop for PowerPlanGuard {
        fn drop(&mut self) {
            restore_power_plan(&self.base);
        }
    }

    /// Run again by the test below as an app with one window, off screen.
    #[test]
    fn game_mode_asks_first_and_ends_only_what_is_safe() {
        use std::process::{Child, Command};
        use windows::{
            Win32::UI::WindowsAndMessaging::{
                CreateWindowExW, DispatchMessageW, GetMessageW, IsWindow, MSG, SW_HIDE, ShowWindow, WINDOW_EX_STYLE,
                WS_POPUP, WS_VISIBLE,
            },
            core::w,
        };
        const APP: &str = "NOHOPE_TEST_WINDOW";
        if let Ok(answer) = std::env::var(APP) {
            // SAFETY: a window of this thread, whose messages it reads until
            // the window is gone. An app that "stays" drops the request.
            unsafe {
                let style = WS_POPUP | WS_VISIBLE;
                let window = CreateWindowExW(WINDOW_EX_STYLE(0), w!("STATIC"), w!(""), style, -9000, -9000, 9, 9, None, None, None, None).unwrap();
                let mut message = MSG::default();
                while IsWindow(Some(window)).as_bool() && GetMessageW(&mut message, None, 0, 0).as_bool() {
                    match (message.message, answer.as_str()) {
                        (WM_CLOSE, "hides") => {
                            let _ = ShowWindow(window, SW_HIDE);
                        }
                        (WM_CLOSE, "stays") => {}
                        _ => {
                            DispatchMessageW(&message);
                        }
                    }
                }
            }
            return;
        }
        let name = thread::current().name().unwrap().to_owned();
        let app = |answer: &str| -> Child {
            let mut child = Command::new(std::env::current_exe().unwrap());
            child.args(["--exact", &name]).env(APP, answer).stdout(std::process::Stdio::null()).spawn().unwrap()
        };
        let mut apps = [
            ("chrome.exe", app("closes")),
            ("obs64.exe", app("stays")),
            ("Discord.exe", app("stays")),
            // One process of this app goes, another keeps its window.
            ("msedge.exe", app("closes")),
            ("msedge.exe", app("stays")),
            // This one leaves its window but goes on in the background.
            ("teams.exe", app("hides")),
        ];
        let bystander = &mut app("stays");
        let names: HashMap<u32, String> = apps.iter().map(|(name, app)| (app.id(), (*name).to_owned())).collect();
        thread::sleep(Duration::from_millis(1500));
        let result = clean_up(|| {
            let running = list_processes();
            names.iter().filter(|(pid, _)| running.contains_key(pid)).map(|(pid, name)| (*pid, name.clone())).collect()
        });
        // An ended process takes a moment to go.
        thread::sleep(Duration::from_millis(500));
        let running: Vec<_> = apps.iter_mut().map(|(_, app)| app.try_wait().unwrap().is_none()).collect();
        let untouched = bystander.try_wait().unwrap().is_none();
        for app in apps.iter_mut().map(|(_, app)| app).chain([bystander]) {
            let _ = app.kill();
            let _ = app.wait();
        }
        assert_eq!(running, [false, true, false, false, true, true], "{result:?}");
        assert!(untouched, "a process that is no target was touched");
        assert_eq!((result.closed_count, result.apps), (2, vec!["Discord.exe".to_owned(), "chrome.exe".to_owned()]));
        assert_eq!(result.left_open, ["msedge.exe", "obs64.exe"]);
    }

    #[test]
    fn the_previous_power_plan_survives_a_launcher_that_was_ended() {
        let balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        let dir = tempfile::tempdir().unwrap();
        let base = dir.path();
        let start = |plan: &str, set| PowerPlanGuard::activate_with(base, || Some(plan.to_owned()), || set);
        // Nothing to restore, and nothing noted when the plan did not change.
        let high = || Some(HIGH_PERF_GUID.to_owned());
        restore_with(base, || panic!("no plan was noted"), |_| panic!("no plan was noted"));
        assert!(start(HIGH_PERF_GUID, true).is_none());
        assert!(start(balanced, false).is_none());
        assert!(!plan_file(base).exists());
        // An ended launcher runs no destructor.
        std::mem::forget(start(balanced, true).unwrap());
        // A failed attempt is made again at the next start, a good one is not.
        restore_with(base, high, |plan| {
            assert_eq!(plan, balanced);
            false
        });
        assert!(plan_file(base).exists());
        restore_with(base, high, |_| true);
        assert!(!plan_file(base).exists());
        // One the player chose meanwhile stays, and the note is not kept.
        std::mem::forget(start(balanced, true).unwrap());
        let saver = || Some("a1841308-3541-4fab-bc81-f71556f20b4a".to_owned());
        restore_with(base, saver, |_| panic!("the player's choice was replaced"));
        assert!(!plan_file(base).exists());
    }
}

#[cfg(not(windows))]
mod win {
    use super::{CpuProcess, GameModeResult};
    use std::path::Path;
    pub fn top_cpu_processes() -> Vec<CpuProcess> {
        Vec::new()
    }
    pub fn close_background_process(_pid: u32, _expected: &str) -> Result<String, String> {
        Err("Only available on Windows".into())
    }
    pub fn game_mode_cleanup() -> GameModeResult {
        GameModeResult {
            closed_count: 0,
            apps: Vec::new(),
            left_open: Vec::new(),
        }
    }
    pub fn set_process_above_normal(_pid: u32) -> bool {
        false
    }
    pub struct PowerPlanGuard;
    impl PowerPlanGuard {
        pub fn activate(_base: &Path) -> Option<Self> {
            None
        }
    }
    pub fn restore_power_plan(_base: &Path) {}
}

pub use win::{PowerPlanGuard, game_mode_cleanup as game_mode_cleanup_now, restore_power_plan, set_process_above_normal};

#[tauri::command]
pub async fn top_cpu_processes() -> Result<Vec<CpuProcess>, String> {
    tauri::async_runtime::spawn_blocking(win::top_cpu_processes)
        .await
        .map_err(|e| e.to_string())
}

#[tauri::command]
pub async fn close_background_process(pid: u32, name: String) -> Result<String, String> {
    tauri::async_runtime::spawn_blocking(move || win::close_background_process(pid, &name))
        .await
        .map_err(|e| e.to_string())?
}

#[tauri::command]
pub async fn game_mode_cleanup() -> Result<GameModeResult, String> {
    tauri::async_runtime::spawn_blocking(win::game_mode_cleanup)
        .await
        .map_err(|e| e.to_string())
}
