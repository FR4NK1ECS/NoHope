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
        collections::HashMap,
        ffi::OsString,
        os::windows::ffi::OsStringExt,
        thread,
        time::{Duration, Instant},
    };
    use windows::Win32::{
        Foundation::{CloseHandle, FILETIME, HANDLE},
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
    };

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

    pub fn close_background_process(pid: u32) -> Result<String, String> {
        if pid <= 4 || pid == std::process::id() {
            return Err("Protected system process".into());
        }
        let procs = list_processes();
        let Some((name, _)) = procs.get(&pid) else {
            return Err("Process already exited".into());
        };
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

    pub fn game_mode_cleanup() -> super::GameModeResult {
        use std::collections::BTreeSet;
        let procs = list_processes();
        let mut closed_count = 0usize;
        let mut apps = BTreeSet::new();
        for (pid, (name, _)) in procs {
            let lower = name.to_ascii_lowercase();
            if is_protected_name(&lower)
                || !super::GAME_MODE_TARGETS.iter().any(|&t| t == lower)
            {
                continue;
            }
            if let Ok(handle) = unsafe { OpenProcess(PROCESS_TERMINATE, false, pid) } {
                let _guard = OwnedHandle(handle);
                if unsafe { TerminateProcess(handle, 0) }.is_ok() {
                    closed_count += 1;
                    apps.insert(name);
                }
            }
        }
        super::GameModeResult {
            closed_count,
            apps: apps.into_iter().collect(),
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

    pub struct PowerPlanGuard {
        previous: Option<String>,
    }

    impl PowerPlanGuard {
        pub fn activate() -> Self {
            let prev = run_powercfg(&["/getactivescheme"]).and_then(|s| extract_guid(&s));
            if prev.as_deref() == Some(HIGH_PERF_GUID) {
                return Self { previous: None };
            }
            if run_powercfg(&["/setactive", HIGH_PERF_GUID]).is_some() {
                Self { previous: prev }
            } else {
                Self { previous: None }
            }
        }

        pub fn keep(mut self) {
            self.previous = None;
        }
    }

    impl Drop for PowerPlanGuard {
        fn drop(&mut self) {
            if let Some(prev) = self.previous.take() {
                let _ = run_powercfg(&["/setactive", &prev]);
            }
        }
    }
}

#[cfg(not(windows))]
mod win {
    use super::{CpuProcess, GameModeResult};
    pub fn top_cpu_processes() -> Vec<CpuProcess> {
        Vec::new()
    }
    pub fn close_background_process(_pid: u32) -> Result<String, String> {
        Err("Only available on Windows".into())
    }
    pub fn game_mode_cleanup() -> GameModeResult {
        GameModeResult {
            closed_count: 0,
            apps: Vec::new(),
        }
    }
    pub fn set_process_above_normal(_pid: u32) -> bool {
        false
    }
    pub struct PowerPlanGuard;
    impl PowerPlanGuard {
        pub fn activate() -> Self {
            Self
        }
        pub fn keep(self) {}
    }
}

pub use win::{PowerPlanGuard, game_mode_cleanup as game_mode_cleanup_now, set_process_above_normal};

#[tauri::command]
pub async fn top_cpu_processes() -> Result<Vec<CpuProcess>, String> {
    tauri::async_runtime::spawn_blocking(win::top_cpu_processes)
        .await
        .map_err(|e| e.to_string())
}

#[tauri::command]
pub async fn close_background_process(pid: u32) -> Result<String, String> {
    tauri::async_runtime::spawn_blocking(move || win::close_background_process(pid))
        .await
        .map_err(|e| e.to_string())?
}

#[tauri::command]
pub async fn game_mode_cleanup() -> Result<GameModeResult, String> {
    tauri::async_runtime::spawn_blocking(win::game_mode_cleanup)
        .await
        .map_err(|e| e.to_string())
}
