use std::{
    collections::HashMap,
    path::PathBuf,
    sync::atomic::{AtomicU32, Ordering},
};
use windows::Win32::{Foundation::HWND as ComWindow, UI::Shell::IVirtualDesktopManager};
use windows_sys::Win32::{
    Foundation::{CloseHandle, HWND},
    Graphics::{Dwm::*, Gdi::*},
    System::Threading::{
        OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION, QueryFullProcessImageNameW,
    },
    UI::{
        HiDpi::{DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetThreadDpiAwarenessContext},
        WindowsAndMessaging::*,
    },
};

static HOST: AtomicU32 = AtomicU32::new(0);

pub fn exclude_host(pid: u32) {
    HOST.store(pid, Ordering::Relaxed);
    // The picker and project placement run on this engine thread, not the WinUI thread.
    unsafe { SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
}

#[derive(Clone, Debug, PartialEq)]
pub struct Window {
    pub handle: isize,
    pub pid: u32,
    pub title: String,
    pub class: String,
    pub app: String,
    pub key: String,
    pub screen: String,
    pub desktop: String,
    pub here: bool,
    pub minimized: bool,
    pub search: String,
}

impl Window {
    pub fn valid(&self) -> bool {
        let mut pid = 0;
        let hwnd = self.handle as HWND;
        unsafe {
            GetWindowThreadProcessId(hwnd, &mut pid) != 0
                && pid == self.pid
                && IsWindowVisible(hwnd) != 0
                && class_name(hwnd) == self.class
        }
    }

    pub fn act(&self, op: &str) -> Result<(), String> {
        let hwnd = self.handle as HWND;
        if !self.valid()
            || title(hwnd) != self.title
            || (!self.key.is_empty()
                && executable(self.pid)
                    .is_none_or(|path| path.to_string_lossy().to_lowercase() != self.key))
        {
            return Err("This window changed or closed. Refresh the list and try again.".into());
        }
        let accepted = unsafe {
            match op {
                "switch" => {
                    if IsIconic(hwnd) != 0 {
                        ShowWindowAsync(hwnd, SW_RESTORE);
                    }
                    SetForegroundWindow(hwnd)
                }
                "minimize" => ShowWindowAsync(hwnd, SW_MINIMIZE),
                "close" => PostMessageW(hwnd, WM_CLOSE, 0, 0),
                _ => return Err("Unrecognized window action.".into()),
            }
        };
        if accepted == 0 {
            return Err("Windows declined the request. Try the Windows taskbar.".into());
        }
        Ok(())
    }
}

pub fn executable(pid: u32) -> Option<PathBuf> {
    unsafe {
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if process.is_null() {
            return None;
        }
        let mut buffer = [0; 4096];
        let mut count = buffer.len() as u32;
        let result = QueryFullProcessImageNameW(process, 0, buffer.as_mut_ptr(), &mut count);
        CloseHandle(process);
        (result != 0).then(|| PathBuf::from(String::from_utf16_lossy(&buffer[..count as usize])))
    }
}

pub fn wide_string(buffer: &[u16]) -> String {
    let len = buffer.iter().position(|&c| c == 0).unwrap_or(buffer.len());
    String::from_utf16_lossy(&buffer[..len])
}

pub(crate) fn monitor_info(screen: HMONITOR) -> Option<MONITORINFOEXW> {
    let mut info = MONITORINFOEXW::default();
    info.monitorInfo.cbSize = size_of::<MONITORINFOEXW>() as u32;
    (unsafe { GetMonitorInfoW(screen, &mut info.monitorInfo) } != 0).then_some(info)
}

pub fn display_name(info: &MONITORINFOEXW) -> String {
    wide_string(&info.szDevice).replace(r"\\.\DISPLAY", "Display ")
}

pub(crate) fn display(hwnd: HWND) -> String {
    monitor_info(unsafe { MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) })
        .as_ref()
        .map(display_name)
        .unwrap_or_else(|| "Display".into())
}

pub(crate) fn class_name(hwnd: HWND) -> String {
    let mut class = [0; 256];
    unsafe { GetClassNameW(hwnd, class.as_mut_ptr(), class.len() as i32) };
    wide_string(&class)
}

fn title(hwnd: HWND) -> String {
    let mut text = [0; 1024];
    unsafe { GetWindowTextW(hwnd, text.as_mut_ptr(), text.len() as i32) };
    wide_string(&text)
}

unsafe extern "system" fn collect(hwnd: HWND, param: isize) -> i32 {
    unsafe {
        let style = GetWindowLongW(hwnd, GWL_EXSTYLE) as u32;
        let mut pid = 0;
        if IsWindowVisible(hwnd) != 0
            && hwnd != GetShellWindow()
            && (style & WS_EX_APPWINDOW != 0
                || (style & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) == 0
                    && GetWindow(hwnd, GW_OWNER).is_null()))
            && GetWindowThreadProcessId(hwnd, &mut pid) != 0
            && pid != std::process::id()
            && pid != HOST.load(Ordering::Relaxed)
        {
            (&mut *(param as *mut Vec<(HWND, u32)>)).push((hwnd, pid));
        }
    }
    1
}

pub fn snapshot(manager: Option<&IVirtualDesktopManager>) -> Result<Vec<Window>, String> {
    let mut handles: Vec<(HWND, u32)> = Vec::new();
    let mut processes = HashMap::new();
    if unsafe { EnumWindows(Some(collect), (&mut handles as *mut _) as isize) } == 0 {
        return Err("Can't read open windows. Try refreshing.".into());
    }
    Ok(handles
        .into_iter()
        .filter_map(|(hwnd, pid)| unsafe {
            let title = title(hwnd);
            if title.trim().is_empty() {
                return None;
            }
            let win = ComWindow(hwnd);
            let here = manager
                .and_then(|m| m.IsWindowOnCurrentVirtualDesktop(win).ok())
                .is_none_or(|b| b.as_bool());
            let mut flags = 0u32;
            DwmGetWindowAttribute(
                hwnd,
                DWMWA_CLOAKED as u32,
                (&mut flags as *mut u32).cast(),
                4,
            );
            if flags != 0 && (here || flags & 1 != 0) {
                return None;
            }
            let desktop = if here {
                "This desktop".into()
            } else {
                manager
                    .and_then(|m| m.GetWindowDesktopId(win).ok())
                    .map(|id| format!("Desktop {:04X}", id.data1 >> 16))
                    .unwrap_or_else(|| "Other desktop".into())
            };
            let (app, key) = processes.entry(pid).or_insert_with(|| {
                let path = executable(pid);
                let name = path
                    .as_ref()
                    .and_then(|p| p.file_stem())
                    .map(|s| s.to_string_lossy().into_owned())
                    .unwrap_or_else(|| format!("Process {pid}"));
                let key = path
                    .map(|p| p.to_string_lossy().to_lowercase())
                    .unwrap_or_default();
                (name, key)
            });
            let screen = display(hwnd);
            let search = format!("{app} {title} {screen} {desktop} {pid}").to_lowercase();
            Some(Window {
                handle: hwnd as isize,
                pid,
                title,
                class: class_name(hwnd),
                app: app.clone(),
                key: key.clone(),
                screen,
                desktop,
                here,
                minimized: IsIconic(hwnd) != 0,
                search,
            })
        })
        .collect())
}
