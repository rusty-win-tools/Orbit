using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record OrbitWindow(int Id, long Version, string Title, string App, string Key,
        string? Group, string Screen, string Desktop, int Pid, bool Minimized, long Handle, bool Here);
    private sealed record Favorite(string Name, string Path);
    private sealed record Project(string Name, int Count, string[] Apps);
    private static readonly JsonSerializerOptions OrbitJson = new() { PropertyNameCaseInsensitive = true };
    private OrbitWindow[] catalog = [];
    private Dictionary<string, string> groupLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> workspaceDrafts = new(StringComparer.OrdinalIgnoreCase);
    private int enginePid;
    private bool restoring, projectBusy, requestCapture, dirtyProject, dirtyFavorite, favoriteBusy, windowFocused = true;
    private TextBox? favoriteSearch;
    private Func<Task>? updateFavorites;
    private Func<Task<bool>>? backFromFavorites;
    private Func<Task<bool>>? backFromProject;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static StackPanel Lines(params UIElement[] children)
    {
        var panel = Stack(children);
        panel.Spacing = 3;
        return panel;
    }

    private static TextBlock Hint(string text)
    {
        var hint = Caption(text);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        return hint;
    }

    private static TextBlock TitleLine(string text)
    {
        var title = Heading(text);
        title.TextWrapping = TextWrapping.Wrap;
        return title;
    }

    private static TextBlock FileLocation(string path)
    {
        var text = Hint(path);
        text.IsTextSelectionEnabled = true;
        return text;
    }

    private static Grid SearchField(TextBox input)
    {
        input.Padding = new Thickness(34, 5, 10, 6);
        ToolTipService.SetToolTip(input, "Focus search (Ctrl+F)");
        return new Grid
        {
            Children = { input, new FontIcon { Glyph = "\uE721", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(11, 0, 0, 0), IsHitTestVisible = false } }
        };
    }

    // Both panes need a finite viewport for list virtualization and DWM thumbnail clipping.
    private static Grid Split(FrameworkElement left, FrameworkElement right, bool projects = false)
    {
        var grid = new Grid();
        var side = new ColumnDefinition();
        grid.ColumnDefinitions.Add(projects ? side : new ColumnDefinition());
        grid.ColumnDefinitions.Add(projects ? new ColumnDefinition() : side);
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(left);
        grid.Children.Add(right);
        void Fit(double width)
        {
            bool narrow = width < 666;
            side.Width = new GridLength(narrow ? 0 : projects ? Math.Clamp(width * .29, 210, 320) : Math.Clamp(width * .34, 268, 380));
            grid.ColumnSpacing = narrow ? 0 : 12;
            grid.RowSpacing = narrow ? 12 : 0;
            grid.RowDefinitions[1].Height = narrow ? new GridLength(projects ? 2 : .8, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumnSpan(left, narrow ? 2 : 1);
            Grid.SetColumn(right, narrow ? 0 : 1);
            Grid.SetColumnSpan(right, narrow ? 2 : 1);
            Grid.SetRow(right, narrow ? 1 : 0);
        }
        Fit(900);
        grid.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        return grid;
    }

    private static Grid Below(FrameworkElement head, FrameworkElement body)
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.Children.Add(head);
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        return grid;
    }

    private static TextBlock Wrap(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static bool Matches(string query, string fields) =>
        query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => fields.Contains(word, StringComparison.OrdinalIgnoreCase));

    private TextBox EditGroup(string key, string current)
    {
        var name = new TextBox { Header = "Workspace for this app", Text = workspaceDrafts.GetValueOrDefault(key) ?? current, MaxLength = 48 };
        name.TextChanged += (_, _) =>
        {
            if (name.Text == current) workspaceDrafts.Remove(key);
            else workspaceDrafts[key] = name.Text;
        };
        return name;
    }

    private static Panel GroupTools(TextBox name, string original, IEnumerable<string> labels)
    {
        var choices = new MenuFlyout();
        foreach (var label in labels.Distinct().Order())
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += (_, _) => name.Text = label;
            choices.Items.Add(item);
        }
        var reset = new Button { Content = "Revert", IsEnabled = name.Text != original };
        name.TextChanged += (_, _) => reset.IsEnabled = name.Text != original;
        reset.Click += (_, _) => name.Text = original;
        return choices.Items.Count == 0 ? RustyUi.Toolbar(reset) :
            RustyUi.Toolbar(new Button { Content = "Use existing…", Flyout = choices }, reset);
    }

    private static bool ShiftDown() => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
        .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private async Task ReadCatalog()
    {
        var data = await CallAsync(new { op = "refresh", host = Environment.ProcessId });
        catalog = data.GetProperty("windows").Deserialize<OrbitWindow[]>(OrbitJson) ?? [];
        groupLabels = new(data.GetProperty("groups").Deserialize<Dictionary<string, string>>() ?? [], StringComparer.OrdinalIgnoreCase);
        enginePid = data.GetProperty("engine").GetInt32();
    }

    private async Task WindowAction(string op, OrbitWindow window)
    {
        if (op == "switch") AllowSetForegroundWindow(enginePid);
        await CallAsync(new { op, id = window.Id, version = window.Version });
        if (op == "switch" && !hostClosing && !hostDialog) ShowWindow(Hwnd, 6);
    }

    private void BuildPages()
    {
        CanClosePreviewAsync = async () =>
        {
            if (projectBusy || restoring || favoriteBusy)
            {
                Notify("Wait for the current operation to finish before closing.");
                return false;
            }
            if (!dirtyFavorite && !dirtyProject && workspaceDrafts.Count == 0) return true;
            return await ConfirmAsync("Discard unsaved edits?", "Pending project selections, workspace labels and favorite edits will be lost. Saved items will not change.", "Discard");
        };
        var search = new TextBox { PlaceholderText = "Title, app, workspace, display or PID" };
        AutomationProperties.SetName(search, "Find open windows");
        var group = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(group, "Group windows by");
        ToolTipService.SetToolTip(group, "Group windows by");
        foreach (string title in new[] { "Recent order", "Workspace", "Application", "Display", "Desktop" })
            group.Items.Add(title);
        group.SelectedIndex = 0;
        var rows = new ListView { SelectionMode = ListViewSelectionMode.Single };
        var live = new GridView { SelectionMode = ListViewSelectionMode.Single, Visibility = Visibility.Collapsed };
        ListViewBase list = rows;
        AutomationProperties.SetName(rows, "Open windows");
        AutomationProperties.SetName(live, "Live previews of open windows");
        static Grid WindowLine(FrameworkElement title, FrameworkElement location, TextBlock pid) =>
            RustyUi.Cells((title, 2.3), (location, 1.6), (pid, .7));
        var columns = RustyUi.Inset(WindowLine(RustyUi.Cell("Window", muted: true),
            RustyUi.Cell("Location", muted: true), RustyUi.Cell("PID", true, true)));
        columns.Padding = new(10, 5, 10, 5);
        var empty = new ScrollViewer { Visibility = Visibility.Collapsed };
        var views = new Grid { Children = { rows, live, empty } };
        int liveColumns = 1;
        void FitGrid()
        {
            if (live.ItemsPanelRoot is not ItemsWrapGrid tiles || live.ActualWidth < 32) return;
            double width = live.ActualWidth - 16;
            liveColumns = Math.Max(1, (int)(width / 210));
            tiles.ItemWidth = Math.Floor(width / liveColumns);
        }
        live.Loaded += (_, _) => FitGrid();
        live.SizeChanged += (_, _) => FitGrid();
        var details = Stack();
        var summary = Hint("Reading open windows…");
        TextBox? workspaceName = null;
        bool refreshing = false;
        async Task RequestClose(OrbitWindow w)
        {
            if (!await ConfirmAsync("Ask this window to close?", $"{w.Title}\n\n{w.App} can still ask you to save.", "Request close")) return;
            await WindowAction("close", w);
            await Refresh();
            Notify("Close requested. The app may still need your input.");
        }

        OrbitWindow? Selected() => (list.SelectedItem as FrameworkElement)?.Tag as OrbitWindow;
        void ShowDetails()
        {
            workspaceName = null;
            details.Children.Clear();
            if (Selected() is not OrbitWindow w)
            {
                details.Children.Add(Hint("Select a window to switch, minimize or assign its app to a workspace."));
                return;
            }
            details.Children.Add(Lines(TitleLine(w.App), Wrap(w.Title)));
            details.Children.Add(RustyUi.Toolbar(
                ActionButton("Switch", () => WindowAction("switch", w), true),
                ActionButton("Minimize", async () => { await WindowAction("minimize", w); await Refresh(); }),
                ActionButton("Request close…", () => RequestClose(w))));
            details.Children.Add(RustyUi.Inset(Lines(
                RustyUi.Cells((Hint("Process ID"), 1), (RustyUi.Cell(w.Pid.ToString(), true), 1)),
                Hint($"{w.Screen}  ·  {w.Desktop}{(w.Minimized ? "  ·  Minimized" : "")}"))));
            if (w.Key.Length == 0)
            {
                details.Children.Add(Wrap("Windows did not expose this app's path. Workspace labels are unavailable."));
                return;
            }
            var name = EditGroup(w.Key, w.Group ?? "");
            workspaceName = name;
            details.Children.Add(name);
            details.Children.Add(GroupTools(name, w.Group ?? "", groupLabels.Values));
            details.Children.Add(Hint("Labels apply to all windows of this app without moving them. Clear to unassign."));
            details.Children.Add(FileLocation(w.Key));
            details.Children.Add(ActionButton("Save label", async () =>
            {
                string value = name.Text;
                await CallAsync(new { op = "assign", id = w.Id, version = w.Version, name = value });
                if (name.Text == value) workspaceDrafts.Remove(w.Key);
                await Refresh();
            }));
        }

        void Filter(bool newQuery = false)
        {
            var old = newQuery ? null : Selected();
            DropThumbnails();
            string Key(OrbitWindow w) => group.SelectedIndex switch
            {
                1 => w.Group ?? "Unassigned", 2 => w.App, 3 => w.Screen, 4 => w.Desktop, _ => ""
            };
            var matches = catalog.Where(w => Matches(search.Text, $"{w.Title} {w.App} {w.Group ?? "Unassigned"} {w.Screen} {w.Desktop} {w.Pid}"))
                .OrderBy(Key, StringComparer.CurrentCultureIgnoreCase);
            list.Items.Clear();
            int selected = 0;
            string? previous = null;
            foreach (var w in matches)
            {
                string key = Key(w);
                var info = Stack();
                info.Spacing = 4;
                if (key.Length != 0 && (key != previous || list == live))
                {
                    var heading = Label(key);
                    ToolTipService.SetToolTip(heading, key);
                    info.Children.Add(heading);
                }
                previous = key;
                if (list == live)
                {
                    info.Children.Add(ThumbnailSlot(w));
                    info.Children.Add(Label(w.Title));
                    info.Children.Add(Caption($"{w.App}  ·  {w.Screen}  ·  {w.Group ?? w.Desktop}"));
                }
                else info.Children.Add(WindowLine(
                    Lines(Label(w.Title), Caption(w.Minimized ? $"Minimized  ·  {w.App}" : w.App)),
                    Lines(RustyUi.Cell(w.Screen), Caption(w.Group ?? w.Desktop)), RustyUi.Cell(w.Pid.ToString(), true)));
                Microsoft.UI.Xaml.Controls.Primitives.SelectorItem item = list == live ? new GridViewItem() : new ListViewItem();
                item.Content = info;
                item.Tag = w;
                item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                item.Padding = new(9, 8, 9, 8);
                string location = $"{w.Screen} · {w.Desktop} · {w.Group ?? "Unassigned"}";
                string identity = $"{w.App} · PID {w.Pid}{(w.Minimized ? " · Minimized" : "")}";
                ToolTipService.SetToolTip(item, $"{w.Title}\n{identity}\n{location}");
                var menu = new MenuFlyout();
                void Option(string text, Func<Task> action)
                {
                    var option = new MenuFlyoutItem { Text = text };
                    option.Click += async (_, _) => await GuardAsync(action);
                    menu.Items.Add(option);
                }
                Option("Switch", () => WindowAction("switch", w));
                Option("Minimize", async () => { await WindowAction("minimize", w); await Refresh(); });
                if (w.Key.Length > 0) Option("Assign workspace", () => { workspaceName?.Focus(FocusState.Programmatic); return Task.CompletedTask; });
                Option("Request close…", () => RequestClose(w));
                menu.Opening += (_, _) => { list.SelectedItem = item; menuOpen = true; SuspendThumbnails(); };
                menu.Closed += (_, _) => menuOpen = false;
                item.ContextFlyout = menu;
                AutomationProperties.SetName(item, $"{w.Title}, {identity}, {location}");
                if (old?.Pid == w.Pid && old.Handle == w.Handle) selected = list.Items.Count;
                list.Items.Add(item);
            }
            bool found = list.Items.Count > 0;
            columns.Visibility = ShowIf(found && list == rows);
            empty.Visibility = ShowIf(!found);
            summary.Text = found ? $"{list.Items.Count} of {catalog.Length} windows  ·  Enter or double-click to switch"
                : $"{catalog.Length} open windows";
            if (found)
            {
                list.SelectedIndex = selected;
                if (newQuery) list.ScrollIntoView(list.SelectedItem);
            }
            else
            {
                empty.Content = catalog.Length == 0
                    ? RustyUi.Empty("\uE8A6", "No open windows", "Open a desktop app, then refresh Orbit.")
                    : RustyUi.Empty("\uE721", "No matching windows", "Try another app, title or workspace. Press Esc to clear the search.");
                ShowDetails();
            }
        }

        async Task Refresh(bool automatic = false)
        {
            if (refreshing) return;
            refreshing = true;
            if (!automatic) summary.Text = "Reading open windows…";
            var before = catalog;
            try
            {
                await ReadCatalog();
                if (hostIndex == 0 && (!automatic || !before.SequenceEqual(catalog))) Filter();
            }
            catch { summary.Text = "Couldn't refresh. Try again."; throw; }
            finally { refreshing = false; }
        }

        search.TextChanged += (_, _) => Filter(true);
        group.SelectionChanged += (_, _) => Filter();
        var page = Below(Stack(RustyUi.Pair(SearchField(search), group, 552, 3), summary),
            Split(Below(columns, views), Card(new ScrollViewer { Content = details })));
        async void SwitchSelected(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter || e.KeyStatus.WasKeyDown) return;
            if (Selected() is not { } w) return;
            e.Handled = true;
            await GuardAsync(() => WindowAction("switch", w));
        }
        search.KeyDown += SwitchSelected;
        foreach (var view in new ListViewBase[] { rows, live })
        {
            view.SelectionChanged += (_, _) => { if (view == list) ShowDetails(); };
            view.DoubleTapped += async (_, _) => { if (Selected() is { } w) await GuardAsync(() => WindowAction("switch", w)); };
            view.KeyDown += SwitchSelected;
        }
        search.PreviewKeyDown += (_, e) =>
        {
            if (list.Items.Count == 0 || e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Tab)) return;
            e.Handled = true;
            int delta = e.Key == VirtualKey.Tab ? (ShiftDown() ? -1 : 1) :
                (e.Key == VirtualKey.Up ? -1 : 1) * (list == live ? liveColumns : 1);
            if (Math.Abs(delta) >= list.Items.Count) delta = Math.Sign(delta);
            list.SelectedIndex = ((list.SelectedIndex + delta) % list.Items.Count + list.Items.Count) % list.Items.Count;
            list.ScrollIntoView(list.SelectedItem);
        };
        var viewButton = new Button { Content = "Live grid…" };
        bool approved = false;
        viewButton.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (list == rows && !approved)
            {
                approved = await ConfirmAsync("Show live window previews?",
                    "Windows will draw visible app contents in Orbit while it has focus. Hide sensitive windows first. No screenshots are saved. This choice lasts until you close Orbit.", "Show previews");
                if (!approved) return;
            }
            DropThumbnails();
            var selected = Selected();
            list.Visibility = Visibility.Collapsed;
            list.Items.Clear();
            list = list == rows ? live : rows;
            list.Visibility = Visibility.Visible;
            viewButton.Content = list == live ? "List view" : "Live grid";
            Filter();
            foreach (FrameworkElement item in list.Items)
                if (item.Tag is OrbitWindow w && w.Handle == selected?.Handle) list.SelectedItem = item;
        });
        AddPage("Windows", "\uE8A6", page, () => Refresh(), RustyUi.Toolbar(viewButton, ActionButton("Refresh", () => Refresh())));
        BuildProjects();
        ReceivePathsAsync = BuildFavorites();
        BuildGroups();
        AddAccelerator(VirtualKey.L, VirtualKeyModifiers.Control, () =>
        {
            if (favoriteBusy || restoring || favoriteSearch == null) return;
            bool quick = hostIndex != 2;
            var target = quick ? favoriteSearch : search;
            target.Text = quick ? search.Text : favoriteSearch.Text;
            GoTo(quick ? 2 : 0);
            if (!quick || !dirtyFavorite)
            {
                target.Focus(FocusState.Keyboard);
                target.Select(target.Text.Length, 0);
            }
        });
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
            (hostIndex == 2 ? favoriteSearch : search)?.Focus(FocusState.Programmatic));
        AddAccelerator(VirtualKey.S, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
            () => { if (!projectBusy && !restoring) { requestCapture = true; GoTo(1); } });
        SetupGrid(live, search, group, () => list, Selected, () => refreshing, async () =>
        {
            if (workspaceName != null && (workspaceName.FocusState != FocusState.Unfocused || workspaceName.Text != (Selected()?.Group ?? ""))) return;
            await Refresh(true);
        });
    }

    private void BuildProjects()
    {
        var saved = Stack();
        var review = Stack();
        var savedPage = new ScrollViewer { Content = saved };
        var reviewPage = new ScrollViewer { Content = review };
        Project[] projects = [];
        bool loaded = false, insideProject = false;
        Func<Task>? saveProject = null;

        async Task Work(Func<Task> action)
        {
            if (projectBusy || restoring) return;
            projectBusy = true;
            savedPage.IsEnabled = reviewPage.IsEnabled = false;
            try { await action(); }
            finally
            {
                projectBusy = false;
                savedPage.IsEnabled = reviewPage.IsEnabled = true;
            }
        }

        async Task<bool> LeaveDraft()
        {
            if (dirtyProject && !await ConfirmAsync("Discard project draft?", "Your name and window selection have not been saved.", "Discard")) return false;
            dirtyProject = false;
            saveProject = null;
            return true;
        }

        async Task RemoveProject(Project project)
        {
            if (!await ConfirmAsync("Remove this project?", $"Delete only the saved layout for {project.Name}.", "Remove") || !await LeaveDraft()) return;
            await CallAsync(new { op = "removeProject", name = project.Name });
            await Reload();
        }

        async Task Reload()
        {
            loaded = false;
            insideProject = false;
            saveProject = null;
            saved.Children.Clear();
            review.Children.Clear();
            review.Children.Add(Lines(Heading("Restore a layout"),
                Wrap("Choose a saved project to match its windows with this desktop. Check positions and approve any missing apps before restoring.")));
            review.Children.Add(RustyUi.Inset(Lines(Heading("Save this desktop"),
                Hint("Use Save layout or Ctrl+Shift+S. Orbit stores the selected titles, paths, positions and states on this PC."))));
            try { projects = (await CallAsync(new { op = "projects" })).Deserialize<Project[]>(OrbitJson) ?? []; }
            catch
            {
                saved.Children.Add(Wrap("Projects unavailable. Repair or move the project data while Orbit is closed. Existing files will not be overwritten."));
                saved.Children.Add(ActionButton("Retry", () => Work(Reload)));
                throw;
            }
            loaded = true;
            if (projects.Length == 0)
                saved.Children.Add(RustyUi.Empty("\uE8B7", "No projects yet", "Arrange your windows and choose Save layout."));
            else saved.Children.Add(Caption($"Saved layouts  ·  {projects.Length}"));
            foreach (var p in projects)
            {
                var button = ActionButton(p.Name, () => Work(() => Preview(p)));
                string apps = string.Join(", ", p.Apps);
                button.Content = Lines(Label(p.Name), Caption($"{p.Count} windows  ·  Preview restore"), Caption(apps));
                ToolTipService.SetToolTip(button, $"{p.Name}\n{apps}");
                AutomationProperties.SetName(button, $"Preview restore for {p.Name}, {p.Count} windows, {apps}");
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var remove = new MenuFlyoutItem { Text = "Remove project…" };
                remove.Click += async (_, _) => await GuardAsync(() => Work(() => RemoveProject(p)));
                button.ContextFlyout = new MenuFlyout { Items = { remove } };
                saved.Children.Add(button);
            }
            reviewPage.ChangeView(null, 0, null, true);
        }

        async Task Capture()
        {
            if (!await LeaveDraft()) return;
            if (!loaded) await Reload();
            insideProject = true;
            review.Children.Clear();
            review.Children.Add(Caption("Reading placements on this desktop…"));
            var data = await CallAsync(new { op = "capture", host = Environment.ProcessId });
            long preview = data.GetProperty("preview").GetInt64();
            review.Children.Clear();
            var name = new TextBox { Header = "Project name", MaxLength = 48, PlaceholderText = "Name this layout" };
            review.Children.Add(name);
            review.Children.Add(Hint("Select up to 64 windows. Titles, executable paths and display geometry are saved on this PC."));
            var choices = new List<CheckBox>();
            var labels = data.GetProperty("groups").Deserialize<string?[]>() ?? [];
            var count = Caption("");
            void UpdateCount()
            {
                int selected = choices.Count(c => c.IsChecked == true);
                count.Text = $"{selected} selected · 64 maximum";
                dirtyProject = selected != 0 || name.Text.Length > 0;
            }
            name.TextChanged += (_, _) => UpdateCount();
            void Select(Func<int, bool> include)
            {
                int remaining = 64;
                for (int i = 0; i < choices.Count; i++) choices[i].IsChecked = include(i) && remaining-- > 0;
                UpdateCount();
            }
            var controls = new List<UIElement>
            {
                ActionButton("Select all", () => { Select(_ => true); return Task.CompletedTask; }),
                ActionButton("Clear", () => { Select(_ => false); return Task.CompletedTask; })
            };
            var groups = labels.OfType<string>().Distinct().Order().ToArray();
            if (groups.Length > 0)
            {
                var list = new ComboBox { PlaceholderText = "Use app group", Width = 164, ItemsSource = groups };
                AutomationProperties.SetName(list, "Select only apps assigned to this workspace");
                list.SelectionChanged += (_, _) =>
                {
                    if (list.SelectedItem is not string label) return;
                    Select(i => labels[i] == label);
                    if (string.IsNullOrWhiteSpace(name.Text)) name.Text = label;
                };
                controls.Add(list);
            }
            review.Children.Add(RustyUi.Toolbar([.. controls]));
            var actions = new Border();
            review.Children.Add(actions);
            foreach (var slot in data.GetProperty("slots").EnumerateArray())
            {
                var b = slot.GetProperty("bounds");
                string image = slot.GetProperty("image").ToString();
                string title = slot.GetProperty("title").ToString();
                string geometry = $"{b.GetProperty("width")} × {b.GetProperty("height")} at ({b.GetProperty("x")}, {b.GetProperty("y")})";
                string destination = $"{slot.GetProperty("screen")}  ·  {slot.GetProperty("state")}";
                var box = new CheckBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = Lines(Wrap(title), Hint($"{Path.GetFileName(image)}  ·  {destination}"), Hint(geometry))
                };
                ToolTipService.SetToolTip(box, image);
                AutomationProperties.SetName(box, $"{title}, {image}, {destination}, {geometry}");
                box.Click += (_, _) => UpdateCount();
                choices.Add(box);
                review.Children.Add(box);
            }
            UpdateCount();
            foreach (var error in data.GetProperty("skipped").EnumerateArray()) review.Children.Add(Wrap(error.ToString()));
            var cancel = ActionButton("Cancel", () => Work(async () => { if (await LeaveDraft()) await Reload(); }));
            if (choices.Count == 0)
            {
                review.Children.Add(RustyUi.Empty("\uE8A6", "No eligible windows", "Open a desktop app on this desktop and try again."));
                actions.Child = RustyUi.Toolbar(ActionButton("Try again", () => Work(Capture)), cancel);
                return;
            }
            async Task Save()
            {
                var ids = Enumerable.Range(0, choices.Count).Where(i => choices[i].IsChecked == true).ToArray();
                string title = name.Text.Trim();
                if (title.Length == 0 || ids.Length is < 1 or > 64) { Notify("Name the project and select 1–64 windows."); return; }
                bool replace = projects.Any(p => p.Name == title);
                if (replace && !await ConfirmAsync("Replace project?", $"Replace the saved layout for {title} with {ids.Length} windows?", "Replace")) return;
                await CallAsync(new { op = "saveProject", name = title, ids, replace, preview });
                dirtyProject = false;
                await Reload();
                Notify("Project saved.", InfoBarSeverity.Success);
            }
            saveProject = Save;
            actions.Child = RustyUi.Toolbar(ActionButton("Save project", () => Work(Save), true), cancel, count);
            reviewPage.ChangeView(null, 0, null, true);
            DispatcherQueue.TryEnqueue(() => name.Focus(FocusState.Keyboard));
        }

        async Task Preview(Project p)
        {
            if (!await LeaveDraft()) return;
            insideProject = true;
            review.Children.Clear();
            review.Children.Add(Caption("Matching open windows…"));
            var data = await CallAsync(new { op = "review", name = p.Name, host = Environment.ProcessId });
            DrawReview(p, data, new());
            reviewPage.ChangeView(null, 0, null, true);
        }

        void DrawReview(Project p, JsonElement data, Dictionary<int, int?> selected)
        {
            long preview = data.GetProperty("preview").GetInt64();
            review.Children.Clear();
            review.Children.Add(TitleLine(p.Name));
            review.Children.Add(Hint("Review every match. Reusing a window clears its earlier assignment. Launch approvals cover all missing slots of that app and expire after this restore or a refresh."));
            var selectors = new Dictionary<int, ComboBox>();
            var approved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var summary = Hint("");
            void UpdateCount() => summary.Text = $"{selected.Values.Count(i => i.HasValue)} windows · {approved.Count} launches";
            review.Children.Add(summary);
            foreach (var row in data.GetProperty("rows").EnumerateArray())
            {
                int id = row.GetProperty("id").GetInt32();
                var b = row.GetProperty("bounds");
                string destination = $"{row.GetProperty("display")}  ·  {b.GetProperty("width")} × {b.GetProperty("height")} at ({b.GetProperty("x")}, {b.GetProperty("y")})  ·  {row.GetProperty("state")}";
                if (row.GetProperty("fallback").GetBoolean()) destination += "  ·  Saved display missing";
                var content = Stack(Lines(TitleLine(row.GetProperty("app").ToString()),
                    Wrap(row.GetProperty("saved").ToString()), Hint(destination)));
                var choices = row.GetProperty("choices");
                if (choices.GetArrayLength() > 0)
                {
                    var box = new ComboBox { Header = "Reuse", HorizontalAlignment = HorizontalAlignment.Stretch };
                    box.Items.Add(new ComboBoxItem { Content = "Skip" });
                    string original = row.GetProperty("saved").ToString();
                    var hint = Hint("");
                    var titles = new Dictionary<int, string>();
                    selected.TryAdd(id, row.GetProperty("exact").GetBoolean() ? row.GetProperty("chosen").GetInt32() : null);
                    box.SelectedIndex = 0;
                    foreach (var item in choices.EnumerateArray())
                    {
                        int candidate = item.GetProperty("id").GetInt32();
                        titles[candidate] = item.GetProperty("title").ToString();
                        string minimized = item.GetProperty("minimized").GetBoolean() ? " · Minimized" : "";
                        string text = $"#{candidate + 1} · PID {item.GetProperty("pid")} · {item.GetProperty("screen")}{minimized} · {titles[candidate]}";
                        var choice = new ComboBoxItem { Tag = candidate, Content = text };
                        ToolTipService.SetToolTip(choice, text);
                        box.Items.Add(choice);
                        if (selected[id] == candidate) box.SelectedIndex = box.Items.Count - 1;
                    }
                    selectors[id] = box;
                    void Describe()
                    {
                        hint.Text = selected[id] is int candidate
                            ? (titles[candidate] == original ? "Matching title" : "Title differs. Verify this choice.") + $"\n{titles[candidate]}"
                            : "Skipped. Choose an open window to reuse it; no new copy will start.";
                        UpdateCount();
                    }
                    box.SelectionChanged += (_, _) =>
                    {
                        int? candidate = (box.SelectedItem as ComboBoxItem)?.Tag as int?;
                        selected[id] = candidate;
                        Describe();
                        if (candidate == null) return;
                        foreach (var (other, control) in selectors)
                            if (other != id && selected[other] == candidate) control.SelectedIndex = 0;
                    };
                    Describe();
                    content.Children.Add(box);
                    content.Children.Add(hint);
                }
                else if (row.GetProperty("missing").GetBoolean())
                {
                    string? path = row.GetProperty("approved").GetString();
                    string image = row.GetProperty("image").GetString() ?? "";
                    if (path != null) approved.Add(path);
                    content.Children.Add(Wrap(path == null ? $"Missing · skipped\n{image}" : $"Launch once · approved\n{path}"));
                    content.Children.Add(ActionButton(path == null ? "Choose .exe to approve…" : "Revoke approval", () => Work(async () =>
                    {
                        var next = await CallAsync(new { op = path == null ? "approve" : "revoke", id, preview, owner = Hwnd.ToInt64() });
                        DrawReview(p, next, selected);
                    })));
                }
                else content.Children.Add(Wrap(row.GetProperty("reason").ToString()));
                review.Children.Add(RustyUi.Inset(content));
            }
            UpdateCount();
            review.Children.Add(ActionButton(approved.Count == 0 ? "Restore windows…" : "Restore and launch…", () => Work(async () =>
            {
                var choices = selected.Where(pair => pair.Value.HasValue).Select(pair => new { id = pair.Key, candidate = pair.Value }).ToArray();
                string[] launches = approved.ToArray();
                if (choices.Length == 0 && launches.Length == 0) { Notify("Choose a window or approve a missing app."); return; }
                string notice = $"Move and resize {choices.Length} open windows as reviewed? Minimized or maximized states may change.";
                if (launches.Length > 0) notice += $"\n\nAlso start {launches.Length} trusted applications once, without arguments, and place matching windows:\n{string.Join("\n", launches)}";
                if (!await ConfirmAsync("Restore window layout?", notice, launches.Length == 0 ? "Restore" : "Restore and launch")) return;
                JsonElement response;
                restoring = true;
                Notify("Restoring the reviewed layout and waiting for any approved applications…");
                try { response = await CallAsync(new { op = "restore", choices, launches, preview }); }
                finally { restoring = false; }
                review.Children.Clear();
                var rows = response.GetProperty("rows").EnumerateArray().ToArray();
                int moved = rows.Count(row => row.GetProperty("status").ToString() == "Restored");
                int skipped = rows.Count(row => row.GetProperty("status").ToString() == "Skipped");
                string totals = $"{moved} restored · {skipped} skipped · {rows.Length - moved - skipped} unconfirmed · {response.GetProperty("started")} started";
                Notify(totals, moved + skipped == rows.Length ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                review.Children.Add(TitleLine($"Restore results · {p.Name}"));
                review.Children.Add(Wrap(totals));
                foreach (var result in rows)
                    review.Children.Add(RustyUi.Cells((RustyUi.Badge(result.GetProperty("status").ToString()), 1),
                        (Lines(Wrap(result.GetProperty("title").ToString()), Hint(result.GetProperty("detail").ToString())), 2.8)));
                review.Children.Add(ActionButton("Preview again", () => Work(() => Preview(p))));
                reviewPage.ChangeView(null, 0, null, true);
            }), true));
            review.Children.Add(RustyUi.Toolbar(ActionButton("Refresh preview", () => Work(() => Preview(p))),
                ActionButton("Remove…", () => Work(() => RemoveProject(p))), ActionButton("Cancel", () => Work(Reload))));
        }

        backFromProject = async () =>
        {
            if (!insideProject) return false;
            await Work(async () => { if (await LeaveDraft()) await Reload(); });
            return true;
        };
        AddAccelerator(VirtualKey.S, VirtualKeyModifiers.Control, async () =>
        {
            if (hostIndex == 1 && saveProject is { } save) await GuardAsync(() => Work(save));
        });
        AddPage("Projects", "\uE8B7", Split(savedPage, Card(reviewPage), true),
            () => Work(async () =>
            {
                if (requestCapture) { requestCapture = false; await Capture(); }
                else if (!dirtyProject) await Reload();
            }), ActionButton("Save layout…", () => Work(Capture), true));
    }

}
