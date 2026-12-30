<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Orbit illustrated with three window previews and the design board selected"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Orbit</h1>
<p align="center">Switch windows by what you remember: a title, an app, a workspace or a screen.</p>
<p align="center"><a href="https://github.com/rusty-win-tools/Orbit/releases/latest">Windows downloads</a> &middot; <a href="#shortcuts">Shortcuts</a> &middot; <a href="#what-stays-on-this-pc">Privacy</a> &middot; <a href="#build-from-source">Build</a></p>

Orbit is a native Rust window switcher for Windows 10 and 11. Press
<kbd>Alt</kbd> + <kbd>Q</kbd> to cycle through open windows, or search a grid
of live previews. Windows keeps its usual Alt+Tab shortcut by default.
Save a project's open windows and restore their layout from **Workspaces**.

## Get Orbit

Sign in with repository access and download the portable ZIP for
[Intel or AMD (x64)](https://github.com/rusty-win-tools/Orbit/releases/latest/download/Orbit-windows-x64.zip)
or [Windows on Arm (ARM64)](https://github.com/rusty-win-tools/Orbit/releases/latest/download/Orbit-windows-arm64.zip).
Extract it and open `Orbit.exe`. The [latest release](https://github.com/rusty-win-tools/Orbit/releases/latest)
also includes standalone executables and `SHA256SUMS.txt`.

## Pick the right window

**Find it by name.** Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>O</kbd>
and type a few words. For example, `studio notes` matches a Notes window
assigned to the Studio workspace. Each word can match a different field,
including the display, desktop or process ID.

**Group related apps.** Right-click a preview, choose **Assign workspace** and
give it a name. Other windows from the same executable join that group. Clear
the name to unassign it. **Workspaces → App groups** keeps those labels
separate from saved projects. Assigning a label alone never moves windows.

**Choose a view.** Group by **Applications**, **Displays** or **Desktops**.
Switch to **List view** to fit more titles, or **Live grid** to see previews.
Right-click an entry to switch, minimize or request a normal close. The app
can still ask you to save your work.

## Save and restore a project

1. Arrange the windows you want on the current virtual desktop. Open
   **Workspaces → Save project** or press **Ctrl+Shift+S** in Orbit.
   Choose individual windows, **Select all**, or **Use app group**.
   Name the project and save it. Capture up to 64 windows per project.
   Saving under the same name offers **Replace project**.
2. In **Workspaces → Projects**, choose **Preview restore**. Review each
   title, destination display, position, size and window state. Orbit first
   matches open windows by executable, title and class. Check changed titles
   and use **Reuse** to select another window of the same app or skip it.
   Assigning the same window twice clears the earlier choice.
3. Missing apps are skipped by default. To start one, choose **Choose .exe
   to approve** and locate the exact trusted executable shown in the preview.
   Approval applies only to this restore. Check the paths and counts, then
   choose **Restore windows** or **Restore and launch**. **Refresh preview**
   rechecks the desktop and clears approvals. **Remove** deletes a saved
   layout after confirmation, never the apps or their files.

Orbit checks again before starting an app, including background processes.
It starts a missing executable at most once, with no arguments, and waits up
to eight seconds for matching windows. Only a manually selected `.exe` on a
fixed local drive can start. Shortcuts, redirected paths, scripts and common
command hosts are not supported. Project data cannot supply launch approval
or commands. Reopen documents, browser tabs and additional windows yourself.

Orbit uses the saved monitor identity where available, falls back to the
primary display if disconnected, and fits positions to the current work area.
It restores normal, maximized and minimized states, using the normal bounds
instead of the minimized icon position. It does not recreate Snap groups or
move windows between virtual desktops. Apps that enforce their own size, run
elevated, share a system host or take longer to open may need manual help.
Review the per-window results, open missing windows, then **Preview again**.

## Shortcuts

| Keys | Action |
| --- | --- |
| Hold <kbd>Alt</kbd>, tap <kbd>Q</kbd> | Cycle through windows. Release Alt to switch. |
| <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>O</kbd> | Bring up Orbit with search ready. |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>S</kbd> | Choose windows for a new project while in Orbit. |
| <kbd>Ctrl</kbd> + <kbd>F</kbd> | Focus the filter. |
| <kbd>Tab</kbd> / <kbd>Shift</kbd> + <kbd>Tab</kbd> | Step forward or back. |
| Arrow keys | Move through the grid. Left and Right edit the query while search has focus. |
| <kbd>Enter</kbd> / <kbd>Esc</kbd> | Switch to the selection or return to the previous window. Esc also cancels project editing or review. |
| <kbd>Ctrl</kbd> + <kbd>B</kbd> | Toggle the icon rail. |

**Shortcuts** reports key conflicts. You can opt into Alt+Tab there if Windows
allows it. Closing Orbit releases its shortcuts.

## What stays on this PC

The Desktop Window Manager draws the previews. Orbit does not save screenshots.
It keeps settings and executable-to-workspace assignments (`workspaces.json`)
under `%LOCALAPPDATA%\Orbit`. Only when you save a project, Orbit writes the
selected window titles, classes, executable paths, display identifiers,
geometry and states to `projects-v1.json` in that folder. Titles can include
document names. Projects stay local; older app groups remain independent.
The catalog refreshes while Orbit has focus or
when requested. Minimized, protected or off-desktop windows may show a frozen
or missing preview, and Windows can refuse activation.

## Build from source

Install [stable Rust](https://rustup.rs) with rustfmt and Clippy, Visual Studio
C++ desktop tools for your architecture and the Windows SDK. Run `.\release.ps1`
in PowerShell to check formatting, run tests and Clippy, and verify
`dist\Orbit-windows-<arch>.zip`. The UI crate is included. Default tests use
synthetic windows and displays; the live catalog check is ignored by default.

The default is native. For a cross-build, install the matching Rust target and
MSVC libraries, then pass `-Architecture arm64` or `-Architecture x64`. Tests
are compiled but not executed when cross-building. GitHub Actions checks pull
requests and `main` on both native architectures. Passing `main` builds publish
a versioned GitHub Release. [Microsoft Store packaging and submission](https://github.com/rusty-win-tools/Orbit/blob/main/store/README.md)
use the same verified binaries.
