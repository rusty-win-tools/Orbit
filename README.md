# Orbit

Open `Orbit.exe` on Windows 10/11 x64. **Alt+Q** cycles through windows while Alt is held. Release Alt to switch. **Ctrl+Alt+O** opens search; use Tab or Shift+Tab to step, Enter to switch, and Esc to go back. **Ctrl+B** toggles the rail. The Shortcuts page reports conflicts. Alt+Tab is opt-in and may be reserved by Windows.

Right-click a card to switch, minimize, request a normal close, or name an application workspace. Assignments follow the executable and are saved locally under `%LOCALAPPDATA%\Orbit`. They do not move windows between Windows desktops. Clear a workspace name to unassign. Group by application, display or Windows desktop without saving any window titles.

Windows DWM draws the live thumbnails; Orbit does not save screenshots. Minimized, protected or off-desktop windows can show a frozen or unavailable preview, and Windows can refuse activation. Use **List view** for denser browsing. The catalog refreshes on demand and while the switcher has focus.

Build with stable Rust MSVC x64, Visual Studio C++ Build Tools and the Windows SDK. `.\release.ps1` checks, builds and verifies `dist\Orbit-windows-x64.zip`. The UI crate and lockfile are included.
