<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Orbit illustrated with three window previews and the design board selected"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Orbit</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Orbit/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Orbit/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Orbit/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Orbit/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center">Switch windows by what you remember: a title, an app, a workspace or a screen.</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#pick-the-right-window">Pick the right window</a> &middot; <a href="#quick-launch-favorites">Quick launch favorites</a> &middot; <a href="#shortcuts">Shortcuts</a> &middot; <a href="#what-stays-on-this-pc">Data</a> &middot; <a href="#build-from-source">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Orbit/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Orbit is a native Rust window switcher for Windows 10 and 11. Press
<kbd>Alt</kbd> + <kbd>Q</kbd> to cycle through open windows, or search a grid
of live previews. Windows keeps its usual Alt+Tab shortcut by default.
Use **Quick launch** to find a favorite app, switch to a window or review
starting it if it's missing.
Save a project's open windows and restore their layout from **Workspaces**.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Orbit/releases/latest/download/Orbit-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Orbit/releases/latest/download/Orbit-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Orbit/releases/latest/download/Orbit-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Orbit/releases/latest/download/Orbit-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Orbit** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Orbit.exe`. Keep `rusty-orbit-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Orbit.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Orbit-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Orbit/releases/latest/download/SHA256SUMS.txt) from the same release.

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

## Quick launch favorites

Press **Ctrl+Alt+O**, then **Ctrl+L**, or choose **Quick launch** in Orbit.
Ctrl+L toggles between Windows and Quick launch without clearing your search.

1. Choose **Add .exe…** and pick a trusted Windows desktop application on
   a fixed local drive. Check the full path, give it a unique label and
   choose **Save favorite**. Save up to 64 apps. Saving never starts one.
2. Search by label, path, app group or open window title. For example,
   `write notes` can find the Notes window of a favorite called Write.
   Each open window gets its own **Switch** row, with the current desktop
   first. Click a row or use the arrow keys and **Enter**.
3. If no window matches the executable, **Launch…** opens a review.
   Check the exact path, then choose **Launch once** or press **Ctrl+Enter**.
   Orbit checks the file and running processes again. It won't start a
   second copy if the app is already running in the background.
4. Choose **Edit…** to rename, **Move up**, **Move down** or choose another
   `.exe`, then save. **Remove…** asks for confirmation and leaves the app
   and its windows alone.

Quick launch accepts GUI applications, not shortcuts, scripts, command
hosts, URLs, arguments, links or network paths. If an app moves or changes
after an update, verify the new file yourself, then use **Edit… → Choose
.exe again…** to select it again. Favorites never approve project launches.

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
| <kbd>Ctrl</kbd> + <kbd>L</kbd> | Toggle Quick launch and Windows, keeping the search. |
| <kbd>Ctrl</kbd> + <kbd>N</kbd> / <kbd>F2</kbd> | In Quick launch, add a favorite or edit the selected one. |
| <kbd>Ctrl</kbd> + <kbd>Enter</kbd> | Save a favorite or confirm **Launch once** on its review screen. |
| <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>S</kbd> | Choose windows for a new project while in Orbit. |
| <kbd>Ctrl</kbd> + <kbd>F</kbd> | Focus the filter. |
| <kbd>Tab</kbd> / <kbd>Shift</kbd> + <kbd>Tab</kbd> | Step forward or back. |
| Arrow keys | Move through the grid. Left and Right edit the query while search has focus. |
| <kbd>Enter</kbd> / <kbd>Esc</kbd> | Switch to the selection or review a missing favorite. Esc cancels editing or review, or returns to the previous window. |
| <kbd>Ctrl</kbd> + <kbd>B</kbd> | Toggle the icon rail. |

**Shortcuts** reports key conflicts. You can opt into Alt+Tab there if Windows
allows it. Closing Orbit releases its shortcuts.

## What stays on this PC

The Desktop Window Manager draws the previews. Orbit does not save screenshots.
It keeps settings and executable-to-workspace assignments (`workspaces.json`)
under `%LOCALAPPDATA%\Rusty\Orbit.WinUI`. Only when you save a project, Orbit writes the
selected window titles, classes, executable paths, display identifiers,
geometry and states to `projects-v1.json` in that folder. Titles can include
document names. Projects stay local; older app groups remain independent.

Quick launch stores only the ordered labels, executable paths and SHA-256
file fingerprints in `favorites-v1.dat` in the same folder. Windows protects
the list for your account. Orbit doesn't scan for apps or save your searches
or launch history. It won't overwrite a list it can't verify. Repair or
rename the file and choose **Reload favorites** to try again.

The catalog refreshes while Orbit has focus or
when requested. Minimized, protected or off-desktop windows may show a frozen
or missing preview, and Windows can refuse activation.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Orbit.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyOrbit.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Orbit.exe` in the build output. Keep `rusty-orbit-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build from source

Install [stable Rust](https://rustup.rs) with rustfmt and Clippy, Visual Studio
C++ desktop tools for your architecture and the Windows SDK. Run `.\release.ps1`
in PowerShell to check formatting, run tests and Clippy, and verify
`dist\Orbit-windows-<arch>.zip`. The UI crate is included. Default tests use
synthetic windows and displays; the live catalog check is ignored by default.

The default is native. For a cross-build, install the matching Rust target and
MSVC libraries, then pass `-Architecture arm64` or `-Architecture x64`. Tests
are compiled but not executed when cross-building. GitHub Actions checks pull
requests and `main` on both native architectures. Passing PR merges to `main` publish
a versioned GitHub Release. [Microsoft Store packaging and submission](https://github.com/rusty-win-tools/Orbit/blob/main/store/README.md)
are paused.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
