use anyhow::{Context, Result, bail, ensure};
use rusty_orbit_engine::{
    Assignments,
    desktop::{self, Window},
    favorites::{Favorite, Library as Favorites, MAX_FAVORITES, Review},
    project::{self, Desktop, Outcome, Plan, Slot, Target},
    restore, save,
};
use serde_json::{Value, json};
use std::{
    collections::BTreeSet,
    fs,
    io::{ErrorKind, Read},
    path::Path,
    process::{Command, Stdio},
    time::Duration,
};

// Reuse the same GUI-PE inspection as the classic picker. A handoff cannot
// create a Favorite or an approval; the trusted picker still has to do that.
#[path = r"..\..\..\src\favorites\windows.rs"]
#[allow(dead_code)]
mod favorite_format;

fn review_input(request: &Value) -> Result<Value> {
    let inputs: Vec<String> = serde_json::from_value(request["inputs"].clone())?;
    let [input] = inputs.as_slice() else {
        bail!("Choose one local desktop application for Quick launch.");
    };
    let mut file = restore::local_file(Path::new(input)).map_err(anyhow::Error::msg)?;
    let size = file.metadata()?.len();
    ensure!(
        (1..=512 * 1024 * 1024).contains(&size),
        "Choose an application up to 512 MB."
    );
    favorite_format::fingerprint(&mut file).map_err(anyhow::Error::msg)?;
    Ok(json!({"path":input,"size":size}))
}

#[derive(Default)]
pub struct Engine {
    version: u64,
    windows: Vec<Window>,
    groups: Assignments,
    projects: project::Library,
    capture: Vec<Slot>,
    preview: u64,
    plan: Option<Plan>,
    favorites: Favorites,
    picked: Option<Favorite>,
    launch: Option<Review>,
}

fn text<'a>(request: &'a Value, key: &str) -> Result<&'a str> {
    request[key]
        .as_str()
        .with_context(|| format!("Missing {key}"))
}

fn label(value: &str) -> Result<&str> {
    let value = value.trim();
    ensure!(
        !value.is_empty() && value.chars().count() <= 48 && !value.contains(project::hidden),
        "Enter a name of 1–48 visible characters."
    );
    Ok(value)
}

fn load(file: &str) -> Result<Vec<u8>> {
    let mut bytes = Vec::new();
    match fs::File::open(crate::data_dir()?.join(file)) {
        Ok(file) => file
            .take(project::MAX_BYTES as u64 + 1)
            .read_to_end(&mut bytes)?,
        Err(e) if e.kind() == ErrorKind::NotFound => return Ok(b"{}".to_vec()),
        Err(e) => return Err(e.into()),
    };
    ensure!(
        bytes.len() <= project::MAX_BYTES,
        "This Orbit file exceeds 4 MB."
    );
    Ok(bytes)
}

fn projects() -> Result<project::Library> {
    project::decode(&load("projects-v1.json")?).map_err(anyhow::Error::msg)
}

fn groups() -> Result<Assignments> {
    let labels: Assignments = serde_json::from_slice(&load("workspaces.json")?)?;
    for name in labels.values() {
        label(name)?;
    }
    Ok(labels)
}

fn select(slots: &[Slot], ids: &[usize]) -> Result<Vec<Slot>> {
    ensure!(
        (1..=project::MAX_WINDOWS).contains(&ids.len())
            && ids.iter().collect::<BTreeSet<_>>().len() == ids.len(),
        "Select 1–64 different windows."
    );
    ids.iter()
        .map(|&id| slots.get(id).cloned().context("Refresh the capture."))
        .collect()
}

fn favorite_position(request: &Value, count: usize, old: Option<usize>) -> Result<usize> {
    let len = count + usize::from(old.is_none());
    ensure!(len <= MAX_FAVORITES, "Save up to 64 favorites.");
    let index = match request.get("position") {
        Some(value) => serde_json::from_value::<usize>(value.clone())?,
        None => old.unwrap_or(count),
    };
    ensure!(index < len, "Choose a position in the favorites list.");
    Ok(index)
}

#[derive(serde::Deserialize)]
struct Reuse {
    id: usize,
    candidate: usize,
}

fn choose_windows(plan: &mut Plan, choices: Vec<Reuse>, launches: Vec<String>) -> Result<()> {
    let approved: BTreeSet<_> = plan
        .entries
        .iter()
        .filter_map(|e| plan.approved(&e.slot.image))
        .map(|p| p.to_string_lossy().into_owned())
        .collect();
    ensure!(
        approved.len() == launches.len()
            && launches.iter().all(|s| approved.contains(s))
            && launches.iter().collect::<BTreeSet<_>>().len() == launches.len(),
        "Review the approved applications again."
    );
    ensure!(
        !choices.is_empty() || !approved.is_empty(),
        "Choose a window to restore."
    );
    let mut slots = BTreeSet::new();
    let mut candidates = BTreeSet::new();
    for choice in &choices {
        let entry = plan
            .entries
            .get(choice.id)
            .context("Unknown window slot.")?;
        ensure!(
            matches!(entry.target, Target::Reuse(_))
                && plan
                    .candidates
                    .get(choice.candidate)
                    .is_some_and(|w| w.here && w.key == entry.slot.image)
                && slots.insert(choice.id)
                && candidates.insert(choice.candidate),
            "Choose each open window once, from the same application and current desktop."
        );
    }
    for i in 0..plan.entries.len() {
        plan.assign(i, None);
    }
    for choice in choices {
        plan.assign(choice.id, Some(choice.candidate));
    }
    Ok(())
}

fn verify_destinations(plan: &Plan, displays: &[project::Display]) -> Result<()> {
    for entry in &plan.entries {
        if !matches!(entry.target, Target::Reuse(Some(_)))
            && plan.approved(&entry.slot.image).is_none()
        {
            continue;
        }
        let old = &entry.placement;
        let next = entry.slot.placement(displays).map_err(anyhow::Error::msg)?;
        ensure!(
            old.display.id == next.display.id
                && old.display.origin == next.display.origin
                && old.display.work_origin == next.display.work_origin
                && old.display.size == next.display.size
                && old.bounds == next.bounds
                && old.fallback == next.fallback,
            "A destination display changed. Refresh this preview and check the new positions."
        );
    }
    Ok(())
}

fn start(path: &Path) -> Result<()> {
    Command::new(path)
        .current_dir(path.parent().context("No application folder.")?)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .context("Windows could not start the approved app.")?;
    Ok(())
}

// Project launches must not inherit the WinUI engine's private protocol pipes.
struct Session<'a>(&'a restore::Windows);
impl Desktop for Session<'_> {
    fn windows(&self) -> Result<Vec<Window>, String> {
        self.0.windows()
    }
    fn displays(&self) -> Result<Vec<project::Display>, String> {
        self.0.displays()
    }
    fn running(&self, image: &str) -> Result<bool, String> {
        self.0.running(image)
    }
    fn place(&self, window: &Window, placement: &project::Placement) -> Result<(), String> {
        self.0.place(window, placement)
    }
    fn start(&self, approval: &project::Approval) -> Result<(), String> {
        let path = approval.path();
        let _guard = restore::local_file(path)?;
        if self.running(&path.to_string_lossy().to_lowercase())? {
            return Err("Already running. Refresh the preview.".into());
        }
        start(path).map_err(|e| format!("{e:#}"))
    }
}

impl Engine {
    fn refresh(&mut self, request: &Value) -> Result<Value> {
        desktop::exclude_host(serde_json::from_value(request["host"].clone())?);
        let labels = groups()?;
        let windows = restore::on_desktop(|d| d.windows())
            .or_else(|_| desktop::snapshot(None))
            .map_err(anyhow::Error::msg)?;
        if windows != self.windows || labels != self.groups {
            self.windows = windows;
            self.groups = labels;
            self.version += 1;
        }
        let windows: Vec<_> = self
            .windows
            .iter()
            .enumerate()
            .map(|(id, w)| {
                json!({"id":id, "version":self.version, "pid":w.pid, "app":w.app,
                "title":w.title, "screen":w.screen, "desktop":w.desktop, "key":w.key,
                "minimized":w.minimized, "group":self.groups.get(&w.key),"handle":w.handle,"here":w.here})
            })
            .collect();
        Ok(json!({"windows":windows,"groups":self.groups,"engine":std::process::id()}))
    }

    fn target(&self, request: &Value) -> Result<&Window> {
        ensure!(
            request["version"].as_u64() == Some(self.version),
            "The window list changed. Select again."
        );
        let id = serde_json::from_value::<usize>(request["id"].clone())?;
        self.windows.get(id).context("Select a window.")
    }

    fn change_project(&mut self, request: &Value, remove: bool) -> Result<Value> {
        let name = label(text(request, "name")?)?;
        let mut next = self.projects.clone();
        if remove {
            ensure!(next.remove(name).is_some(), "Project not found.");
        } else {
            ensure!(
                request["preview"].as_u64() == Some(self.preview),
                "Capture the windows again."
            );
            ensure!(
                !next.contains_key(name) || request["replace"] == true,
                "Confirm replacement first."
            );
            let ids: Vec<usize> = serde_json::from_value(request["ids"].clone())?;
            next.insert(name.into(), select(&self.capture, &ids)?);
        }
        let bytes = serde_json::to_vec(&next)?;
        project::decode(&bytes).map_err(anyhow::Error::msg)?;
        ensure!(
            projects()? == self.projects,
            "Projects changed on disk. Reload before saving."
        );
        save(&crate::data_dir()?.join("projects-v1.json"), bytes)?;
        self.projects = next;
        self.plan = None;
        self.capture.clear();
        self.preview += 1;
        Ok(Value::Null)
    }

    fn review(&mut self, name: &str, host: u32) -> Result<Value> {
        desktop::exclude_host(host);
        self.plan = None;
        self.capture.clear();
        self.preview += 1;
        ensure!(
            self.projects == projects()?,
            "The project library changed. Reload it before reviewing."
        );
        let saved = self.projects.get(name).context("Select a project.")?;
        let plan =
            restore::on_desktop(|d| Plan::review(d, saved.clone())).map_err(anyhow::Error::msg)?;
        self.plan = Some(plan);
        self.review_view()
    }

    fn review_view(&self) -> Result<Value> {
        let plan = self.plan.as_ref().context("Refresh the preview.")?;
        let rows: Vec<_> = plan.entries.iter().enumerate().map(|(id,e)| {
            let chosen = match e.target {
                Target::Reuse(i) => i,
                _ => None,
            };
            let matched = chosen.map(|i| &plan.candidates[i]);
            let choices:Vec<_> = plan.candidates.iter().enumerate()
                .filter(|(_,w)| w.here && w.key == e.slot.image)
                .map(|(i,w)|json!({"id":i,"title":w.title,"screen":w.screen,"pid":w.pid,"minimized":w.minimized})).collect();
            let message = match &e.target {
                Target::Blocked(reason) => reason.as_str(),
                Target::Missing => "Missing · skipped unless you approve this exact application.",
                _ => "",
            };
            let p = &e.placement;
            json!({"id":id,"saved":e.slot.title,"app":e.slot.app(),"current":matched.map(|w| &w.title),
                "image":e.slot.image,"choices":choices,"chosen":chosen,"missing":matches!(e.target,Target::Missing),
                "approved":plan.approved(&e.slot.image),
                "exact":matched.is_some_and(|w| w.title == e.slot.title && w.class == e.slot.class) && !p.fallback,
                "display":p.display.name,"fallback":p.fallback,"bounds":p.bounds,"state":p.state.label(),"reason":message})
        }).collect();
        Ok(json!({"preview":self.preview, "rows":rows}))
    }

    fn restore(&mut self, request: &Value) -> Result<Value> {
        let mut plan = self.plan.take().context("Preview this project again.")?;
        self.preview += 1;
        choose_windows(
            &mut plan,
            serde_json::from_value(request["choices"].clone())?,
            serde_json::from_value(request["launches"].clone())?,
        )?;
        ensure!(
            self.projects == projects()?,
            "The project library changed. Reload it before restoring."
        );
        let report = restore::on_desktop(|d| {
            verify_destinations(&plan, &d.displays()?).map_err(|e| e.to_string())?;
            plan.restore(&Session(d), Duration::from_secs(8))
        })
        .map_err(anyhow::Error::msg)?;
        let rows: Vec<_> = report
            .results
            .into_iter()
            .map(|(title, outcome)| {
                let (status, detail) = match outcome {
                    Outcome::Restored(detail) => ("Restored", detail),
                    Outcome::Skipped(detail) => ("Skipped", detail),
                    Outcome::Failed(detail) => ("Not confirmed", detail),
                };
                json!({"title":title,"status":status,"detail":detail})
            })
            .collect();
        Ok(json!({"started":report.started,"rows":rows}))
    }

    fn favorite(&self, request: &Value) -> Result<(usize, Favorite)> {
        let key = text(request, "path")?;
        self.favorites
            .entries()
            .iter()
            .enumerate()
            .find(|(_, f)| f.path().to_str() == Some(key))
            .map(|(id, f)| (id, f.clone()))
            .context("Reload favorites before continuing.")
    }

    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        match text(request, "op")? {
            "refresh" => self.refresh(request),
            op @ ("switch" | "close" | "minimize") => {
                self.target(request)?.act(op).map_err(anyhow::Error::msg)?;
                Ok(Value::Null)
            }
            "groups" => {
                self.groups = groups()?;
                Ok(json!(self.groups))
            }
            op @ ("assign" | "renameGroup") => {
                let key = if op == "assign" {
                    &self.target(request)?.key
                } else {
                    let key = text(request, "key")?;
                    ensure!(self.groups.contains_key(key), "Refresh app groups.");
                    key
                };
                ensure!(
                    !key.is_empty(),
                    "Windows did not provide this application's path."
                );
                let mut next = self.groups.clone();
                let name = text(request, "name")?.trim();
                if name.is_empty() {
                    next.remove(key);
                } else {
                    next.insert(key.to_owned(), label(name)?.to_owned());
                }
                let bytes = serde_json::to_vec(&next)?;
                ensure!(
                    bytes.len() <= project::MAX_BYTES,
                    "Too many workspace labels."
                );
                ensure!(
                    groups()? == self.groups,
                    "Assignments changed on disk. Refresh first."
                );
                save(&crate::data_dir()?.join("workspaces.json"), bytes)?;
                self.groups = next;
                Ok(Value::Null)
            }
            "projects" => {
                self.plan = None;
                self.capture.clear();
                self.preview += 1;
                self.projects = projects()?;
                Ok(Value::Array(
                    self.projects
                        .iter()
                        .map(|(name, slots)| {
                            let apps = slots.iter().map(Slot::app).collect::<BTreeSet<_>>();
                            json!({"name":name,"count":slots.len(),"apps":apps})
                        })
                        .collect(),
                ))
            }
            "capture" => {
                self.plan = None;
                self.capture.clear();
                self.preview += 1;
                desktop::exclude_host(serde_json::from_value(request["host"].clone())?);
                self.groups = groups()?;
                let result = restore::on_desktop(restore::capture).map_err(anyhow::Error::msg)?;
                self.capture = result.slots;
                let labels: Vec<_> = self
                    .capture
                    .iter()
                    .map(|s| self.groups.get(&s.image))
                    .collect();
                Ok(
                    json!({"preview":self.preview, "slots":self.capture, "groups":labels, "skipped":result.skipped}),
                )
            }
            "saveProject" => self.change_project(request, false),
            "removeProject" => self.change_project(request, true),
            "review" => self.review(
                text(request, "name")?,
                serde_json::from_value(request["host"].clone())?,
            ),
            op @ ("approve" | "revoke" | "restore") => {
                ensure!(
                    request["preview"].as_u64() == Some(self.preview),
                    "This preview is stale. Review again."
                );
                if op == "restore" {
                    return self.restore(request);
                }
                let plan = self.plan.as_mut().context("Preview this project again.")?;
                let id = serde_json::from_value::<usize>(request["id"].clone())?;
                let entry = plan.entries.get(id).context("Unknown slot.")?;
                ensure!(
                    matches!(entry.target, Target::Missing),
                    "Only missing apps can be approved."
                );
                let image = entry.slot.image.clone();
                if op == "revoke" {
                    plan.revoke(&image);
                } else if let Some(approval) =
                    restore::choose(serde_json::from_value(request["owner"].clone())?, &image)
                        .map_err(anyhow::Error::msg)?
                {
                    plan.approve(approval);
                }
                self.preview += 1;
                self.review_view()
            }
            "favorites" => {
                self.picked = None;
                self.launch = None;
                self.favorites =
                    Favorites::load(&crate::data_dir()?).map_err(anyhow::Error::msg)?;
                Ok(Value::Array(
                    self.favorites
                        .entries()
                        .iter()
                        .map(|f| json!({"name":f.label,"path":f.path()}))
                        .collect(),
                ))
            }
            "cancelFavorite" => {
                self.picked = None;
                self.launch = None;
                Ok(Value::Null)
            }
            "reviewInput" => review_input(request),
            "pick" => {
                let owner = serde_json::from_value(request["owner"].clone())?;
                let Some(app) = Favorite::pick(owner).map_err(anyhow::Error::msg)? else {
                    return Ok(Value::Null);
                };
                if let Some(expected) = request["expected"].as_str() {
                    ensure!(
                        app.path().to_string_lossy().to_lowercase() == expected.to_lowercase(),
                        "That is not the reviewed application. Select the exact .exe shown."
                    );
                }
                let response = json!({"name":app.label, "path":app.path()});
                self.picked = Some(app);
                Ok(response)
            }
            "addFavorite" | "editFavorite" => {
                let old = if request["op"] == "editFavorite" {
                    Some(
                        self.favorites
                            .entries()
                            .iter()
                            .position(|app| app.path().to_str() == request["original"].as_str())
                            .context("Reload favorites.")?,
                    )
                } else {
                    None
                };
                let mut app = if request["replace"] == true || old.is_none() {
                    self.picked
                        .clone()
                        .context("Choose the application again.")?
                } else {
                    self.favorites.entries()[old.context("Select a favorite.")?].clone()
                };
                ensure!(
                    app.path().to_str() == Some(text(request, "path")?),
                    "Review the chosen app again."
                );
                app.label = label(text(request, "name")?)?.into();
                let position = favorite_position(request, self.favorites.entries().len(), old)?;
                self.favorites
                    .save(&crate::data_dir()?, old, Some((position, app)))
                    .map_err(anyhow::Error::msg)?;
                self.picked = None;
                self.launch = None;
                Ok(Value::Null)
            }
            op @ ("earlier" | "later") => {
                let (id, app) = self.favorite(request)?;
                let position = if op == "earlier" {
                    id.saturating_sub(1)
                } else {
                    (id + 1).min(self.favorites.entries().len() - 1)
                };
                self.favorites
                    .save(&crate::data_dir()?, Some(id), Some((position, app)))
                    .map_err(anyhow::Error::msg)?;
                Ok(Value::Null)
            }
            "removeFavorite" => {
                let (id, _) = self.favorite(request)?;
                self.favorites
                    .save(&crate::data_dir()?, Some(id), None)
                    .map_err(anyhow::Error::msg)?;
                self.launch = None;
                Ok(Value::Null)
            }
            "reviewLaunch" => {
                self.launch = None;
                let (_, app) = self.favorite(request)?;
                self.favorites
                    .unchanged(&crate::data_dir()?)
                    .map_err(anyhow::Error::msg)?;
                self.launch = Some(Review::prepare(app).map_err(anyhow::Error::msg)?);
                Ok(Value::Null)
            }
            "launch" => {
                let review = self.launch.take().context("Review the favorite first.")?;
                let path = review.app().path();
                ensure!(
                    path.to_str() == Some(text(request, "path")?),
                    "Review the favorite again."
                );
                self.favorites
                    .unchanged(&crate::data_dir()?)
                    .map_err(anyhow::Error::msg)?;
                let _guard = review.locked_file().map_err(anyhow::Error::msg)?;
                start(path)?;
                Ok(Value::Null)
            }
            _ => bail!("Unknown Orbit command."),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Inventory;
    impl Desktop for Inventory {
        fn windows(&self) -> Result<Vec<Window>, String> {
            Ok(vec![Window {
                handle: 1,
                pid: 1,
                title: "A".into(),
                class: "Demo".into(),
                app: "Demo".into(),
                key: r"c:\tools\demo.exe".into(),
                screen: "Desk".into(),
                desktop: "Current".into(),
                here: true,
                minimized: false,
                search: String::new(),
            }])
        }
        fn displays(&self) -> Result<Vec<project::Display>, String> {
            Ok(vec![project::Display {
                id: "Desk".into(),
                name: "Desk".into(),
                primary: true,
                origin: [0, 0],
                work_origin: [0, 0],
                size: [800, 600],
            }])
        }
        fn running(&self, _: &str) -> Result<bool, String> {
            Ok(false)
        }
        fn place(&self, _: &Window, _: &project::Placement) -> Result<(), String> {
            unreachable!()
        }
        fn start(&self, _: &project::Approval) -> Result<(), String> {
            unreachable!()
        }
    }

    fn sample_slot() -> Slot {
        Slot {
            image: r"c:\tools\demo.exe".into(),
            title: "A".into(),
            class: "Demo".into(),
            monitor: "Desk".into(),
            screen: "Desk".into(),
            state: project::State::Normal,
            work_size: [800, 600],
            bounds: project::Bounds {
                x: 0,
                y: 0,
                width: 400,
                height: 300,
            },
        }
    }

    #[test]
    fn preview_requires_an_explicit_choice_for_changed_titles_or_disconnected_displays() {
        for (title, monitor, exact) in [
            ("A", "Desk", true),
            ("Edited", "Desk", false),
            ("A", "Away", false),
        ] {
            let slot = Slot {
                title: title.into(),
                monitor: monitor.into(),
                ..sample_slot()
            };
            let engine = Engine {
                plan: Some(Plan::review(&Inventory, vec![slot]).unwrap()),
                ..Default::default()
            };
            let view = engine.review_view().unwrap();
            let row = &view["rows"][0];
            assert_eq!(row["exact"], exact);
            assert_eq!(row["fallback"], monitor != "Desk");
            assert_eq!(row["choices"][0]["title"], "A");
            assert_eq!(row["chosen"], row["choices"][0]["id"]);
        }
    }

    #[test]
    fn reviewed_windows_are_unique_and_launch_paths_cannot_supply_approval() {
        let slot = sample_slot();
        let mut plan = Plan::review(&Inventory, vec![slot.clone(), slot]).unwrap();
        assert!(choose_windows(&mut plan, vec![], vec![r"c:\tools\demo.exe".into()]).is_err());
        assert!(
            choose_windows(
                &mut plan,
                vec![
                    Reuse {
                        id: 0,
                        candidate: 0
                    },
                    Reuse {
                        id: 1,
                        candidate: 0
                    }
                ],
                vec![]
            )
            .is_err()
        );
        choose_windows(
            &mut plan,
            vec![Reuse {
                id: 1,
                candidate: 0,
            }],
            vec![],
        )
        .unwrap();
        assert!(matches!(plan.entries[0].target, Target::Reuse(None)));
        assert!(matches!(plan.entries[1].target, Target::Reuse(Some(0))));
        let mut displays = Inventory.displays().unwrap();
        verify_destinations(&plan, &displays).unwrap();
        displays[0].work_origin[0] = 12;
        assert!(verify_destinations(&plan, &displays).is_err());
        displays[0].work_origin[0] = 0;
        displays[0].id = "New panel".into();
        assert!(verify_destinations(&plan, &displays).is_err());
        plan.assign(1, None);
        verify_destinations(&plan, &displays).unwrap();
    }

    #[test]
    fn editing_a_favorite_reorders_it_without_allocating_an_extra_slot() {
        assert_eq!(favorite_position(&json!({}), 2, None).unwrap(), 2);
        assert_eq!(
            favorite_position(&json!({"position":0}), 2, Some(1)).unwrap(),
            0
        );
        assert!(favorite_position(&json!({"position":2}), 2, Some(1)).is_err());
        assert!(favorite_position(&json!({"position":-1}), 2, None).is_err());
        assert!(favorite_position(&json!({}), 64, None).is_err());
        assert_eq!(
            favorite_position(&json!({"position":63}), 64, Some(0)).unwrap(),
            63
        );
    }

    #[test]
    fn handoff_is_single_app_only_and_never_grants_launch_authority() {
        let mut engine = Engine::default();
        for inputs in [
            json!([]),
            json!(["a.exe", "b.exe"]),
            json!([r"\\server\share\app.exe"]),
            json!([r"C:\tool.cmd"]),
            json!([r"C:\app.exe /a"]),
        ] {
            assert!(
                engine
                    .handle(&json!({"op":"reviewInput","inputs":inputs}))
                    .is_err()
            );
            assert!(engine.picked.is_none() && engine.launch.is_none());
        }
    }

    #[test]
    fn labels_cannot_be_empty_hidden_or_oversized() {
        assert_eq!(label("  Studio  ").unwrap(), "Studio");
        for value in [" ", "Spoof\u{202e}", &"a".repeat(49)] {
            assert!(label(value).is_err());
        }
    }

    #[test]
    fn stale_or_unreviewed_commands_do_not_reach_the_desktop() {
        let mut engine = Engine::default();
        for request in [
            json!({"op":"close", "version":4, "id":0}),
            json!({"op":"restore", "ids":[0]}),
            json!({"op":"launch", "path":r"C:\App.exe"}),
        ] {
            assert!(engine.handle(&request).is_err());
        }
        assert!(select(&[], &[0, 0]).is_err());
        assert!(select(&[], &[]).is_err());
    }
}
