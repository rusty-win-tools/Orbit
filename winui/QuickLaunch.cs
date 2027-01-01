using System.Text.Json;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record FavoriteHit(Favorite App, OrbitWindow? Window);

    private async Task<bool> ConfirmLaunch(Favorite app)
    {
        if (hostDialog || hostClosing || hostIndex != 2) return false;
        var dialog = new ContentDialog
        {
            Title = "Start this trusted app?", XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Content = new ScrollViewer
            {
                MaxHeight = Math.Max(180, Root.ActualHeight * .45),
                Content = Stack(TitleLine(app.Name), FileLocation(app.Path),
                    Wrap("Orbit will recheck this application and start it without arguments only if it is unchanged and not running."),
                    Hint("Ctrl+Enter · Launch once    Esc · Cancel"))
            },
            PrimaryButtonText = "Launch once", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        bool approved = false, shown = false;
        dialog.Opened += (_, _) => shown = true;
        dialog.PreviewKeyDown += (_, e) =>
        {
            bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
            if (!shown || e.Key != VirtualKey.Enter || e.KeyStatus.WasKeyDown ||
                !Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.Shift)) return;
            e.Handled = true;
            approved = true;
            dialog.Hide();
        };
        hostDialog = true;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary || approved; }
        finally { hostDialog = false; }
    }

    private Func<string[], Task> BuildFavorites()
    {
        var filter = new TextBox { PlaceholderText = "Label, path, workspace or window title" };
        favoriteSearch = filter;
        AutomationProperties.SetName(filter, "Find a favorite or open window");
        var status = Hint("");
        var entries = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        AutomationProperties.SetName(entries, "Quick launch matches");
        var details = Stack();
        var empty = new ScrollViewer { Visibility = Visibility.Collapsed };
        var listing = Below(Stack(SearchField(filter), status),
            Split(new Grid { Children = { entries, empty } }, Card(new ScrollViewer { Content = details })));
        var editor = new ScrollViewer { Visibility = Visibility.Collapsed };
        var page = new Grid { Children = { listing, editor } };
        Favorite[] apps = [];
        Func<Task>? saveChanges = null;
        bool available = false;

        async Task Work(Func<Task> action)
        {
            if (favoriteBusy || restoring) return;
            favoriteBusy = true;
            editor.IsEnabled = false;
            try { await action(); }
            finally { favoriteBusy = false; editor.IsEnabled = true; }
        }

        FavoriteHit? Selected() => (entries.SelectedItem as ListViewItem)?.Tag as FavoriteHit;

        async Task Open(FavoriteHit hit)
        {
            if (dirtyFavorite || !available || hostIndex != 2) return;
            if (hit.Window is { } w)
            {
                await WindowAction("switch", w);
                return;
            }
            var app = hit.App;
            await CallAsync(new { op = "reviewLaunch", path = app.Path });
            if (!await ConfirmLaunch(app))
            {
                await CallAsync(new { op = "cancelFavorite" });
                return;
            }
            await CallAsync(new { op = "launch", path = app.Path });
            Notify("Launch requested. Orbit will refresh the window list.", InfoBarSeverity.Success);
        }

        void ShowDetails()
        {
            details.Children.Clear();
            if (Selected() is not { } hit)
            {
                details.Children.Add(Hint(!available ? "Reload favorites to check this list again." :
                    "Switch to a running window or review its executable before launching. Saving a favorite never starts it."));
                return;
            }
            var app = hit.App;
            details.Children.Add(TitleLine(app.Name));
            if (groupLabels.TryGetValue(app.Path, out var group)) details.Children.Add(Hint($"Workspace  ·  {group}"));
            if (hit.Window is { } w)
                details.Children.Add(Lines(Wrap(w.Title), Hint($"{w.Screen} · {w.Desktop} · PID {w.Pid}")));
            details.Children.Add(ActionButton(hit.Window == null ? "Review launch…" : "Switch to window", () => Work(() => Open(hit)), true));
            details.Children.Add(FileLocation(app.Path));
            details.Children.Add(RustyUi.Toolbar(ActionButton("Edit…", () => Work(() => Edit(app))),
                ActionButton("Remove…", () => Work(() => Remove(app)))));
            int index = Array.IndexOf(apps, app);
            async Task Move(string op)
            {
                await CallAsync(new { op, path = app.Path });
                await Reload(app.Path);
            }
            if (apps.Length > 1)
            {
                var up = ActionButton("Move up", () => Work(() => Move("earlier")));
                var down = ActionButton("Move down", () => Work(() => Move("later")));
                up.IsEnabled = index > 0;
                down.IsEnabled = index < apps.Length - 1;
                details.Children.Add(Lines(Caption($"Position {index + 1} of {apps.Length}"), RustyUi.Toolbar(up, down)));
            }
        }

        void Render(string? keep = null, long? handle = null)
        {
            entries.Items.Clear();
            int selected = -1;
            void Add(Favorite app, OrbitWindow? window)
            {
                string title = window == null ? app.Name : $"{app.Name}  ·  {window.Title}";
                string where = window == null ? app.Path :
                    $"{window.Screen} · {window.Desktop}{(window.Minimized ? " · Minimized" : "")}";
                string action = window == null ? "Launch…" : "Switch";
                var row = new ListViewItem
                {
                    Tag = new FavoriteHit(app, window), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = Row(new FontIcon { Glyph = window == null ? "\uE734" : "\uE8A6", FontSize = 16 },
                        Lines(Label(title), Caption(where)), RustyUi.Badge(action)), Padding = new(10, 8, 10, 8)
                };
                AutomationProperties.SetName(row, $"{action} · {title} · {where}");
                ToolTipService.SetToolTip(row, $"{title}\n{app.Path}");
                if (keep == app.Path && (selected < 0 || handle == window?.Handle)) selected = entries.Items.Count;
                entries.Items.Add(row);
            }
            foreach (var app in apps)
            {
                string common = $"{app.Name} {app.Path} {groupLabels.GetValueOrDefault(app.Path)}";
                var windows = catalog.Where(w => w.Key.Equals(app.Path, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(w => w.Here).ToArray();
                if (windows.Length == 0 && Matches(filter.Text, common)) Add(app, null);
                foreach (var w in windows)
                    if (Matches(filter.Text, $"{common} {w.App} {w.Title} {w.Screen} {w.Desktop} {w.Pid}")) Add(app, w);
            }
            empty.Visibility = ShowIf(entries.Items.Count == 0);
            if (entries.Items.Count > 0)
            {
                entries.SelectedIndex = Math.Max(0, selected);
                entries.ScrollIntoView(entries.SelectedItem);
            }
            else
            {
                empty.Content = apps.Length == 0
                    ? RustyUi.Empty("\uE734", "No favorites yet", "Choose Add .exe or press Ctrl+N to save a trusted desktop app.")
                    : RustyUi.Empty("\uE721", "No matching favorites", "Try a label, path or window title. Press Esc to clear the search.");
                ShowDetails();
            }
            status.Text = $"{apps.Length} of 64 favorites  ·  {entries.Items.Count} matches  ·  ↑ ↓ Choose  ·  Enter Switch or review  ·  F2 Edit";
        }

        void CloseEditor()
        {
            saveChanges = null;
            dirtyFavorite = false;
            editor.Content = null;
            editor.Visibility = Visibility.Collapsed;
            listing.Visibility = Visibility.Visible;
            if (hostIndex == 2) filter.Focus(FocusState.Keyboard);
        }

        async Task Reload(string? select = null)
        {
            if (dirtyFavorite)
            {
                if (!await ConfirmAsync("Discard favorite edits?", "Reload the saved list?", "Discard")) return;
                CloseEditor();
            }
            select ??= Selected()?.App.Path;
            available = false;
            apps = [];
            empty.Visibility = Visibility.Collapsed;
            entries.Items.Clear();
            details.Children.Clear();
            status.Text = "Reading favorites and open windows…";
            try
            {
                await ReadCatalog();
                apps = (await CallAsync(new { op = "favorites" })).Deserialize<Favorite[]>(OrbitJson) ?? [];
                available = true;
                Render(select);
            }
            catch
            {
                status.Text = "Favorites unavailable. The saved list won't be overwritten. Repair or move the file while Orbit is closed, then reload.";
                throw;
            }
        }

        async Task Remove(Favorite app)
        {
            if (!await ConfirmAsync("Remove favorite?", $"{app.Name}\n{app.Path}\n\nOnly the favorite will be removed. Its files and windows will remain.", "Remove")) return;
            await CallAsync(new { op = "removeFavorite", path = app.Path });
            CloseEditor();
            await Reload();
        }

        async Task<Favorite?> Pick(string? expected = null)
        {
            var result = await CallAsync(new { op = "pick", expected, owner = Hwnd.ToInt64() });
            return result.ValueKind == JsonValueKind.Null ? null : result.Deserialize<Favorite>(OrbitJson);
        }

        async Task CancelEdit()
        {
            await CallAsync(new { op = "cancelFavorite" });
            CloseEditor();
        }

        async Task Edit(Favorite? old, Favorite? reviewed = null)
        {
            if (dirtyFavorite) { Notify("Save or cancel your edits first."); return; }
            if (!available) throw new InvalidOperationException("Reload favorites before editing.");
            if (old == null && apps.Length >= 64) throw new InvalidOperationException("Remove a favorite before adding another.");
            var chosen = old ?? reviewed ?? await Pick();
            if (chosen == null) return;
            dirtyFavorite = true;
            bool replace = old == null;
            var label = new TextBox { Header = "Favorite label", Text = chosen.Name, MaxLength = 48 };
            var path = FileLocation(chosen.Path);
            int position = old == null ? apps.Length : Array.IndexOf(apps, old);
            int count = apps.Length + (old == null ? 1 : 0);
            var order = Caption("");
            var up = new Button { Content = "Move up" };
            var down = new Button { Content = "Move down" };
            void Position()
            {
                order.Text = $"Position {position + 1} of {count}";
                up.IsEnabled = position > 0;
                down.IsEnabled = position + 1 < count;
            }
            up.Click += (_, _) => { position--; Position(); };
            down.Click += (_, _) => { position++; Position(); };
            Position();
            async Task Save()
            {
                if (old != null && replace && !await ConfirmAsync("Replace trusted application?", $"Verify the selected executable again:\n{chosen.Path}", "Replace")) return;
                await CallAsync(new { op = old == null ? "addFavorite" : "editFavorite", path = chosen.Path, original = old?.Path, position, replace, name = label.Text });
                CloseEditor();
                filter.Text = "";
                await Reload(chosen.Path);
                Notify("Favorite saved. No application was started.", InfoBarSeverity.Success);
            }
            saveChanges = Save;
            var actions = new List<UIElement> { ActionButton("Save favorite", () => Work(Save), true), ActionButton("Cancel", () => Work(CancelEdit)) };
            if (old != null) actions.Add(ActionButton("Remove…", () => Work(() => Remove(old))));
            var fields = Stack(Heading(old == null ? "New favorite" : "Edit favorite"), label, order, RustyUi.Toolbar(up, down));
            var executable = RustyUi.Inset(Stack(Heading("Application"), path, ActionButton("Choose .exe again…", () => Work(async () =>
                {
                    if (await Pick() is not Favorite next) return;
                    chosen = next;
                    path.Text = next.Path;
                    replace = true;
                })), Hint("Save only an app you trust. Saving never launches it. Choose the .exe again after an update.")));
            editor.Content = Card(Stack(RustyUi.Pair(fields, executable, 630), RustyUi.Toolbar([.. actions]),
                Hint("Ctrl+Enter · Save    Esc · Cancel")));
            listing.Visibility = Visibility.Collapsed;
            editor.Visibility = Visibility.Visible;
            DispatcherQueue.TryEnqueue(() => { label.Focus(FocusState.Keyboard); label.SelectAll(); });
        }

        updateFavorites = async () =>
        {
            if (!available || dirtyFavorite || favoriteBusy || hostReceivingInputs) return;
            var before = catalog;
            var labels = groupLabels;
            await ReadCatalog();
            if (hostIndex != 2 || dirtyFavorite || favoriteBusy || before.SequenceEqual(catalog) && labels.SequenceEqual(groupLabels)) return;
            var selected = Selected();
            Render(selected?.App.Path, selected?.Window?.Handle);
        };
        backFromFavorites = async () =>
        {
            if (favoriteBusy) return true;
            if (dirtyFavorite) await Work(CancelEdit);
            else if (filter.Text.Length != 0) filter.Text = "";
            else return false;
            return true;
        };
        entries.SelectionChanged += (_, _) => ShowDetails();
        entries.ItemClick += async (_, e) =>
        {
            if ((e.ClickedItem as ListViewItem)?.Tag is FavoriteHit hit) await GuardAsync(() => Work(() => Open(hit)));
        };
        filter.TextChanged += (_, _) => { if (available) Render(); };
        filter.PreviewKeyDown += async (_, e) =>
        {
            if (entries.Items.Count == 0 || e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Tab or VirtualKey.Enter)) return;
            e.Handled = true;
            if (e.Key == VirtualKey.Enter)
            {
                if (!e.KeyStatus.WasKeyDown && Selected() is { } hit) await GuardAsync(() => Work(() => Open(hit)));
                return;
            }
            int count = entries.Items.Count;
            int step = e.Key == VirtualKey.Up || e.Key == VirtualKey.Tab && ShiftDown() ? -1 : 1;
            entries.SelectedIndex = (entries.SelectedIndex + step + count) % count;
            entries.ScrollIntoView(entries.SelectedItem);
        };
        AddAccelerator(VirtualKey.N, VirtualKeyModifiers.Control, async () => { if (hostIndex == 2) await GuardAsync(() => Work(() => Edit(null))); });
        AddAccelerator(VirtualKey.F2, VirtualKeyModifiers.None, async () =>
        {
            if (hostIndex == 2 && !dirtyFavorite && Selected() is { } hit) await GuardAsync(() => Work(() => Edit(hit.App)));
        });
        AddAccelerator(VirtualKey.Enter, VirtualKeyModifiers.Control, async () =>
        {
            if (hostIndex == 2 && saveChanges is { } save) await GuardAsync(() => Work(save));
        });
        AddPage("Quick launch", "\uE734", page, () => dirtyFavorite ? Task.CompletedTask : Work(() => Reload()),
            RustyUi.Toolbar(ActionButton("Reload favorites", () => Work(() => Reload())), ActionButton("Add .exe…", () => Work(() => Edit(null)), true)));
        return async inputs =>
        {
            if (dirtyFavorite || favoriteBusy || restoring || projectBusy)
                throw new InvalidOperationException("Finish your current edit or restore before reviewing a new app.");
            await Work(async () =>
            {
                var data = await CallAsync(new { op = "reviewInput", inputs });
                var expected = data.GetProperty("path").ToString();
                if (!await ConfirmAsync("Review Quick launch application?",
                    $"{expected}\n{data.GetProperty("size").GetInt64():N0} bytes\n\nChoose this exact .exe in the trusted picker to review it as a favorite. Nothing will be saved or launched automatically.", "Choose .exe…")) return;
                await Reload();
                if (await Pick(expected) is not { } app) return;
                await Edit(null, app);
                GoTo(2);
            });
        };
    }
}
