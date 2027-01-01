using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private record struct PixelRect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public PixelRect Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PixelSize { public int Width, Height; }
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out PixelSize size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out uint value, uint size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, in ThumbnailProperties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern int GetWindowDisplayAffinity(nint hwnd, out uint affinity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint hwnd, string name);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern int IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern int IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern int ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern int UnregisterHotKey(nint hwnd, int id);
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern int SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern int RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wparam, nint lparam);

    private sealed class Thumbnail(OrbitWindow window)
    {
        private nint handle;
        private PixelRect last;
        public void Release()
        {
            if (handle != 0) DwmUnregisterThumbnail(handle);
            handle = 0;
            last = default;
        }
        public void Place(nint destination, Rect space, double scale)
        {
            nint hwnd = (nint)window.Handle;
            if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != window.Pid || IsWindowVisible(hwnd) == 0 ||
                DwmGetWindowAttribute(hwnd, 14, out uint cloaked, sizeof(uint)) < 0 || cloaked != 0 ||
                IsIconic(hwnd) != 0 || GetProp(hwnd, "RustyStage.Private") != 0 || GetProp(GetAncestor(hwnd, 3), "RustyStage.Private") != 0 ||
                (GetWindowDisplayAffinity(hwnd, out uint affinity) != 0 && affinity != 0))
            {
                Release();
                return;
            }
            if (handle == 0 && DwmRegisterThumbnail(destination, hwnd, out handle) < 0) return;
            if (DwmQueryThumbnailSourceSize(handle, out var source) < 0 || source.Width <= 0 || source.Height <= 0)
            {
                Release();
                return;
            }
            double ratio = Math.Min(space.Width / source.Width, space.Height / source.Height);
            double w = source.Width * ratio, h = source.Height * ratio;
            double x = space.Left + (space.Width - w) / 2, y = space.Top + (space.Height - h) / 2;
            int Px(double n) => (int)Math.Round(n * scale);
            var target = new PixelRect(Px(x), Px(y), Px(x + w), Px(y + h));
            if (target == last) return;
            var props = new ThumbnailProperties { Flags = 1 | 4 | 8, Visible = 1, Opacity = 255, Destination = target };
            if (DwmUpdateThumbnailProperties(handle, props) < 0) Release();
            else last = target;
        }
    }

    private readonly Dictionary<Border, Thumbnail> thumbnails = [];
    private readonly DispatcherTimer gridTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly HashSet<int> hotkeys = [];
    private SubclassProc? hotkeyProc;
    private bool menuOpen;

    private Border ThumbnailSlot(OrbitWindow window)
    {
        var body = Caption(!window.Here ? "Other desktop" : window.Minimized ? "Minimized" : "No preview");
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.VerticalAlignment = VerticalAlignment.Center;
        var slot = RustyUi.Inset(body);
        slot.Height = 108;
        if (window.Here && !window.Minimized)
        {
            slot.Loaded += (_, _) => thumbnails.TryAdd(slot, new Thumbnail(window));
            slot.Unloaded += (_, _) => { if (thumbnails.Remove(slot, out var item)) item.Release(); };
        }
        return slot;
    }

    private void SuspendThumbnails()
    {
        foreach (var thumb in thumbnails.Values) thumb.Release();
    }

    private void DropThumbnails()
    {
        SuspendThumbnails();
        thumbnails.Clear();
    }

    private void UpdateGrid(GridView live)
    {
        if (hostIndex != 0 || !windowFocused || hostDialog || menuOpen || live.Visibility != Visibility.Visible ||
            !live.IsLoaded || hostClosing || hostCheckingClose || VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count > 0)
        {
            SuspendThumbnails();
            return;
        }
        Rect BoundsOf(FrameworkElement element) =>
            element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Rect pane = BoundsOf(live);
        foreach (var (slot, thumbnail) in thumbnails)
        {
            if (!slot.IsLoaded) { thumbnail.Release(); continue; }
            Rect bounds = BoundsOf(slot);
            // DWM draws outside XAML clipping. Never let an offscreen tile cover navigation or a dialog.
            if (bounds.Width < 1 || bounds.Height < 1 || bounds.Left < pane.Left - 1 || bounds.Top < pane.Top - 1 ||
                bounds.Right > pane.Right + 1 || bounds.Bottom > pane.Bottom + 1) thumbnail.Release();
            else thumbnail.Place(Hwnd, bounds, Root.XamlRoot.RasterizationScale);
        }
    }

    private void SetupGrid(GridView live, TextBox search, ComboBox group, Func<ListViewBase> list, Func<OrbitWindow?> selected, Func<bool> refreshing, Func<Task> refresh)
    {
        const int find = 0x4F01, cycle = 0x4F02, altTab = 0x4F03;
        const nuint subclass = 0x4F52;
        bool updating = false, cycling = false;
        long lastRead = Environment.TickCount64;
        long previous = 0, cursor = 0;
        uint previousPid = 0;
        int steps = 0;
        Activated += (_, e) =>
        {
            windowFocused = e.WindowActivationState != WindowActivationState.Deactivated;
            if (!windowFocused) { cycling = false; SuspendThumbnails(); }
            else lastRead = 0;
        };
        async Task ReturnToWindow()
        {
            if (catalog.FirstOrDefault(w => w.Handle == previous && w.Pid == previousPid) is { } window)
                await WindowAction("switch", window);
            else ShowWindow(Hwnd, 6);
            previous = 0;
        }
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, async () =>
        {
            cycling = false;
            if (projectBusy || restoring || favoriteBusy || hostReceivingInputs || menuOpen ||
                VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count > 0) return;
            await GuardAsync(async () =>
            {
                if (hostIndex == 1 && backFromProject != null && await backFromProject()) return;
                if (hostIndex == 2 && backFromFavorites != null && await backFromFavorites()) return;
                if (hostIndex == 0 && search.Text.Length > 0) search.Text = "";
                else await ReturnToWindow();
            });
        });
        void Invoke(int id)
        {
            if (hostDialog || hostClosing || hostCheckingClose || hostReceivingInputs || projectBusy || favoriteBusy ||
                restoring || !hotkeys.Contains(id)) return;
            if (!cycling || id == find)
            {
                nint front = GetForegroundWindow();
                if (front != Hwnd)
                {
                    previous = front;
                    GetWindowThreadProcessId(front, out previousPid);
                }
                cursor = previous;
                if (IsIconic(Hwnd) != 0) ShowWindow(Hwnd, 9);
                Activate();
                SetForegroundWindow(Hwnd);
                search.Text = "";
                group.SelectedIndex = 0;
                GoTo(0);
                search.Focus(FocusState.Programmatic);
                steps = 0;
                cycling = id != find;
            }
            if (cycling) steps++;
        }
        hotkeyProc = (hwnd, message, wp, lp, _, _) =>
        {
            if (message == 0x0312 && hotkeys.Contains((int)wp))
            {
                DispatcherQueue.TryEnqueue(() => Invoke((int)wp));
                return 0;
            }
            return DefSubclassProc(hwnd, message, wp, lp);
        };
        bool installed = SetWindowSubclass(Hwnd, hotkeyProc, subclass, 0) != 0;
        var shortcuts = Stack(Heading("Global shortcuts"),
            Hint("Enable shortcuts for this session. Closing Orbit releases them. Release Alt to switch to the selected window."));
        void Shortcut(int id, string keys, string description, VirtualKey key, uint modifiers)
        {
            var state = Hint("Windows shortcut service unavailable.");
            state.Visibility = ShowIf(!installed);
            var toggle = new ToggleSwitch { IsEnabled = installed };
            AutomationProperties.SetName(toggle, $"{keys}, {description}");
            toggle.Toggled += (_, _) =>
            {
                state.Visibility = Visibility.Collapsed;
                if (toggle.IsOn)
                {
                    if (RegisterHotKey(Hwnd, id, modifiers | 0x4000u, (uint)key) == 0)
                    {
                        toggle.IsOn = false;
                        state.Text = "Unavailable · Windows or another app owns this shortcut.";
                        state.Visibility = Visibility.Visible;
                        return;
                    }
                    hotkeys.Add(id);
                }
                else
                {
                    if (hotkeys.Remove(id)) UnregisterHotKey(Hwnd, id);
                }
            };
            shortcuts.Children.Add(RustyUi.Inset(Lines(Row(Label(keys), new Grid(), toggle), Hint(description), state)));
        }
        Shortcut(find, "Ctrl+Alt+O", "Find windows", VirtualKey.O, 3);
        Shortcut(cycle, "Alt+Q", "Cycle through windows", VirtualKey.Q, 1);
        Shortcut(altTab, "Alt+Tab", "Replace Windows switching when permitted", VirtualKey.Tab, 1);
        var keys = Stack(Heading("In Orbit"));
        void KeyRow(string chord, string action) =>
            keys.Children.Add(RustyUi.Cells((Wrap(chord), 1), (Hint(action), 1.6)));
        KeyRow("Ctrl+F", "Focus the filter");
        KeyRow("Tab / Shift+Tab", "Step through matches in search");
        KeyRow("Ctrl+L", "Toggle Quick launch with the same search");
        KeyRow("Ctrl+Shift+S", "Capture a project");
        KeyRow("Ctrl+S", "Save a project draft");
        KeyRow("Ctrl+N / F2", "Add or edit a favorite");
        KeyRow("Ctrl+Enter", "Save a favorite or confirm a reviewed launch");
        KeyRow("Esc", "Cancel, clear search or return");
        AddPage("Shortcuts", "\uE765", new ScrollViewer { Content = RustyUi.Pair(Card(shortcuts), Card(keys), 684) });
        gridTimer.Tick += async (_, _) =>
        {
            if (updating || hostClosing) return;
            updating = true;
            try
            {
                await GuardAsync(async () =>
                {
                    UpdateGrid(live);
                    if (!windowFocused || hostDialog || menuOpen || hostCheckingClose || hostReceivingInputs)
                    {
                        cycling = false;
                        return;
                    }
                    if (hostIndex != 0)
                    {
                        cycling = false;
                        if (hostIndex == 2 && updateFavorites != null && Environment.TickCount64 - lastRead > 2500)
                        {
                            lastRead = Environment.TickCount64;
                            await updateFavorites();
                        }
                        return;
                    }
                    if (cycling)
                    {
                        if (refreshing()) return;
                        var view = list();
                        if (steps > 0 && view.Items.Count > 0)
                        {
                            int i = Array.FindIndex(view.Items.Cast<FrameworkElement>().ToArray(), item =>
                                item.Tag is OrbitWindow w && w.Handle == cursor);
                            view.SelectedIndex = (i + steps) % view.Items.Count;
                            view.ScrollIntoView(view.SelectedItem);
                            cursor = selected()?.Handle ?? 0;
                            steps = 0;
                        }
                        if (GetAsyncKeyState(0x12) >= 0)
                        {
                            cycling = false;
                            if (selected() is { } target) await WindowAction("switch", target);
                        }
                    }
                    else if (Environment.TickCount64 - lastRead > 2500)
                    {
                        lastRead = Environment.TickCount64;
                        await refresh();
                    }
                });
            }
            finally { updating = false; }
        };
        gridTimer.Start();
    }

    private void BuildGroups()
    {
        var entries = Stack();
        async Task Load()
        {
            var result = await CallAsync(new { op = "groups" });
            var groups = result.Deserialize<Dictionary<string, string>>() ?? [];
            entries.Children.Clear();
            entries.Children.Add(Hint("Each label applies to all windows of one executable. Editing it never moves a window."));
            if (groups.Count == 0)
                entries.Children.Add(RustyUi.Empty("\uE902", "No apps assigned", "Select an open window on the Windows page and save a workspace label."));
            foreach (var group in groups.GroupBy(p => p.Value).OrderBy(g => g.Key))
            {
                entries.Children.Add(TitleLine(group.Key));
                var apps = new List<FrameworkElement>();
                foreach (var (key, current) in group)
                {
                    var name = EditGroup(key, current);
                    async Task Save(string value)
                    {
                        if (string.IsNullOrWhiteSpace(value) && !await ConfirmAsync("Unassign this app?", key, "Unassign")) return;
                        await CallAsync(new { op = "renameGroup", key, name = value });
                        workspaceDrafts.Remove(key);
                        await Load();
                    }
                    AutomationProperties.SetName(name, $"Workspace for {Path.GetFileName(key)}");
                    apps.Add(Card(Stack(Lines(Label(Path.GetFileName(key)), FileLocation(key)), name, GroupTools(name, current, groups.Values),
                        RustyUi.Toolbar(ActionButton("Save label", () => Save(name.Text)), ActionButton("Unassign…", () => Save(""))))));
                }
                entries.Children.Add(RustyUi.Tiles(apps, 310, 3));
            }
        }
        AddPage("App groups", "\uE902", new ScrollViewer { Content = entries }, Load);
    }

    partial void OnPreviewClosed()
    {
        gridTimer.Stop();
        DropThumbnails();
        foreach (int id in hotkeys) UnregisterHotKey(Hwnd, id);
        if (hotkeyProc != null) RemoveWindowSubclass(Hwnd, hotkeyProc, 0x4F52);
    }
}
