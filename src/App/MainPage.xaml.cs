using System.Diagnostics;
using ControlsEditor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlsEditor;

public sealed partial class MainPage : Page
{
    static readonly string[] ShowOptions = ["All controls", "Assigned", "Not assigned", "Custom here", "Conflicts", "Device not connected"];

    readonly string folder;
    readonly IntPtr window;
    Workspace? workspace;
    IReadOnlyList<InputDevice> devices = [];
    Dictionary<Guid, string> knownNames = [];
    List<ScopeRow> scopes = [];
    List<BindingRow> rows = [];
    Scope scope = Scope.Main;
    bool loading, dialogOpen;

    // Press-to-find: while the search box has focus, a wheel button or pedal becomes the search.
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    InputDevices? searchInputs;
    Binding? pressed;
    string pressedText = "";

    public MainPage(string folder, IntPtr window)
    {
        (this.folder, this.window) = (folder, window);
        loading = true;
        InitializeComponent();
        CategoryBox.ItemsSource = new[] { "All categories" }.Concat(Controls.Categories).ToList();
        CategoryBox.SelectedIndex = 0;
        ShowBox.ItemsSource = ShowOptions;
        ShowBox.SelectedIndex = 0;
        loading = false;
        searchTimer.Tick += SearchTimer_Tick;
        Unloaded += (_, _) => StopListening();
        Load();
    }

    public bool HasChanges => workspace?.Plan().Count > 0;

    bool Load()
    {
        try { workspace = new(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ControlsFileException)
        {
            workspace = null;
            Say(InfoBarSeverity.Error, "Could not open your iRacing controls", $"{e.Message}\nTo use another folder, start the app with --folder <path>.");
            Heading.Text = "No controls loaded";
            BindingList.ItemsSource = CarList.ItemsSource = null;
            SaveButton.IsEnabled = NewGroupButton.IsEnabled = false;
            GroupTools.Visibility = GroupBox.Visibility = Visibility.Collapsed;
            return false;
        }
        Message.IsOpen = false;
        knownNames = JoyCalib.ReadNames(folder);
        RefreshDevices();
        NewGroupButton.IsEnabled = true;
        rows = [.. workspace.Names.Select(n => new BindingRow(n))];
        RefreshAll();
        return true;
    }

    void RefreshDevices()
    {
        try { devices = InputDevices.List(); }
        catch (SharpGen.Runtime.SharpGenException e)
        {
            devices = [];
            Say(InfoBarSeverity.Warning, "Could not read game controllers", e.Message);
        }
    }

    bool Connected(Guid g) => devices.Any(d => d.Instance == g);

    /// <summary>One wheel can appear as several devices, so the part of the GUID that tells them apart is shown.</summary>
    string DeviceName(Guid g) =>
        $"{devices.FirstOrDefault(d => d.Instance == g)?.Name ?? knownNames.GetValueOrDefault(g) ?? "Unknown device"} [{g.ToString("D").Split('-')[3]}]";

    void RefreshAll()
    {
        if (workspace is null) return;
        scopes = [new(Scope.Main), .. workspace.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => new ScopeRow(Scope.Group(g.Name))),
            .. workspace.Cars.OrderBy(CarCatalog.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => new ScopeRow(Scope.Car(c)))];
        if (scopes.All(s => s.Scope != scope)) scope = Scope.Main;
        foreach (var s in scopes) s.Refresh(workspace);
        foreach (var r in rows) r.Refresh(workspace, scope, DeviceName, Connected);
        ApplyCarFilter();
        ApplyFilter();
        RefreshStatus();
    }

    void RefreshStatus()
    {
        var plan = workspace!.Plan();
        SaveButton.IsEnabled = plan.Count > 0;
        ReloadButton.Content = plan.Count > 0 ? "Discard changes" : "Reload";
        Status.Text = plan.Count == 0 ? "No unsaved changes" : "Unsaved changes";
        var group = CurrentGroup;
        Heading.Text = ScopeRow.TitleOf(scope);
        Subheading.Text = scope.Kind switch
        {
            ScopeKind.Main => $"iRacing profile: {Workspace.MainProfile}. Groups and cars follow these bindings, except where they have their own.",
            _ when workspace.Unreadable.TryGetValue(scope.Name, out var why) => $"This profile could not be read and will not be changed: {why}",
            ScopeKind.Group => (workspace.ProfileFor(scope) == Workspace.MainProfile ? "Bind something here to make an iRacing profile for this group."
                : $"iRacing profile: {scope.Name}. iRacing loads it for this group's cars.") + " Everything else follows the main bindings.",
            _ when workspace.OwnChoice(scope.Name) is { } own => $"In iRacing you chose the profile {own} for this car, so these bindings are not used.",
            _ => $"iRacing profile: {workspace.ProfileFor(scope)}. Changes here make a profile for this car only. Everything else follows {(group is null ? "" : $"the group {group.Name}, then ")}the main bindings.",
        };
        GroupTools.Visibility = scope.Kind == ScopeKind.Group ? Visibility.Visible : Visibility.Collapsed;
        GroupBox.Visibility = scope.Kind == ScopeKind.Car && workspace.Groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        loading = true;
        var names = new[] { "No group" }.Concat(workspace.Groups.Select(g => g.Name)).ToList();
        GroupBox.ItemsSource = names;
        GroupBox.SelectedIndex = group is null ? 0 : names.IndexOf(group.Name, 1);
        GroupBox.IsEnabled = scope.Kind == ScopeKind.Car && !workspace.Unreadable.ContainsKey(scope.Name);
        loading = false;
    }

    /// <summary>The selected group, or the selected car's group.</summary>
    CarGroup? CurrentGroup => scope.Kind == ScopeKind.Car ? workspace!.GroupOf(scope.Name)
        : workspace!.Groups.FirstOrDefault(g => scope == Scope.Group(g.Name));

    /// <summary>After an edit: update in place, so the list keeps its scroll position.</summary>
    void Edited()
    {
        foreach (var s in scopes) s.Refresh(workspace!);
        foreach (var r in rows) r.Refresh(workspace!, scope, DeviceName, Connected);
        RefreshStatus();
    }

    void ApplyCarFilter()
    {
        loading = true;
        var q = CarSearch.Text.Trim();
        var shown = scopes.Where(s => s.Scope == Scope.Main || s.Scope == scope
            || s.Matches(q)
                && (CustomOnly.IsChecked != true || s.Customized)).ToList();
        CarList.ItemsSource = shown;
        CarList.SelectedItem = shown.First(s => s.Scope == scope);
        loading = false;
    }

    void ApplyFilter()
    {
        var q = Search.Text.Trim();
        var category = CategoryBox.SelectedIndex > 0 ? (string)CategoryBox.SelectedItem : null;
        var shown = rows.Where(r =>
            (category is null || r.Category == category)
            && (pressed is not null ? r.Binding.Uses(pressed) : r.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Assigned && r.BindingText.Contains(q, StringComparison.OrdinalIgnoreCase))
            && ShowBox.SelectedIndex switch
            {
                1 => r.Assigned, 2 => !r.Assigned, 3 => r.Overridden, 4 => r.Conflict != "", 5 => r.Offline != "", _ => true,
            }).ToList();
        BindingList.ItemsSource = shown;
        EmptyText.Text = shown.Count > 0 || rows.Count == 0 ? "" : pressed is not null ? $"Nothing uses {pressed.InputText.Replace("Axis", "axis").Replace("Button", "button").Replace("Hat", "hat")}." : "No controls match.";
    }

    void CarFilter_Changed(object sender, RoutedEventArgs e) { if (!loading && workspace is not null) ApplyCarFilter(); }
    void Filter_Changed(object sender, RoutedEventArgs e) { if (!loading) ApplyFilter(); }

    void Search_Changed(object sender, RoutedEventArgs e)
    {
        if (Search.Text != pressedText) pressed = null; // typed over
        if (!loading) ApplyFilter();
    }

    void Search_GotFocus(object sender, RoutedEventArgs e)
    {
        StopListening();
        try { searchInputs = new(window); }
        catch (SharpGen.Runtime.SharpGenException) { return; } // typing still works
        searchTimer.Start();
    }

    void Search_LostFocus(object sender, RoutedEventArgs e) => StopListening();

    void StopListening()
    {
        searchTimer.Stop();
        searchInputs?.Dispose();
        searchInputs = null;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    void SearchTimer_Tick(object? sender, object e)
    {
        // Do not react to driving while another window, such as the sim, is in front.
        if (GetForegroundWindow() != window) { searchInputs?.Restart(); return; }
        if (searchInputs?.Poll(true, true) is not { } input) return;
        pressed = input;
        pressedText = input.Describe(DeviceName);
        loading = true;
        CategoryBox.SelectedIndex = ShowBox.SelectedIndex = 0; // other filters could hide the answer
        loading = false;
        Search.Text = pressedText;
        Search.SelectAll(); // so typing starts a new search
        ApplyFilter();
    }

    void Car_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || workspace is null || CarList.SelectedItem is not ScopeRow row) return;
        scope = row.Scope;
        foreach (var r in rows) r.Refresh(workspace, scope, DeviceName, Connected);
        ApplyFilter();
        RefreshStatus();
    }

    static BindingRow RowOf(object sender) => (BindingRow)((FrameworkElement)sender).Tag;

    void Clear_Click(object sender, RoutedEventArgs e) => Try(() => workspace!.Set(scope, RowOf(sender).Name, Binding.None));
    void Reset_Click(object sender, RoutedEventArgs e) => Try(() => workspace!.Reset(scope, RowOf(sender).Name));

    async void Bind_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        using var dialog = new CaptureDialog(workspace!, scope, row, window, DeviceName);
        var answer = await ShowAsync(dialog);
        if (answer == ContentDialogResult.None || dialog.Result is not { } b) return;
        RefreshDevices();
        Try(() =>
        {
            workspace!.Set(scope, row.Name, b);
            if (answer == ContentDialogResult.Primary)
                foreach (var other in dialog.Conflicts) workspace.Set(scope, other, Binding.None);
        });
    }

    void Try(Action edit)
    {
        try { edit(); Edited(); }
        catch (ControlsFileException e) { Say(InfoBarSeverity.Error, "Not changed", e.Message); }
    }

    async void NewGroup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new GroupDialog(workspace!, null);
        switch (await ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                scope = Scope.Group(workspace!.AddGroup(dialog.GroupName, dialog.SelectedCars).Name);
                break;
            case ContentDialogResult.Secondary:
                int n = workspace!.AddSuggestedGroups();
                Say(InfoBarSeverity.Informational, n == 0 ? "No groups to add" : $"Added {n} group{(n == 1 ? "" : "s")}",
                    n == 0 ? "The suggested groups exist already, or their cars are in other groups." : "Bindings have not changed.");
                break;
            default: return;
        }
        RefreshAll();
    }

    async void EditGroup_Click(object sender, RoutedEventArgs e)
    {
        var group = CurrentGroup!;
        var dialog = new GroupDialog(workspace!, group);
        if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;
        // Members whose folder is missing on this PC are not listed in the dialog; keep them.
        var cars = dialog.SelectedCars.Concat(group.Cars.Except(workspace!.Cars, StringComparer.OrdinalIgnoreCase)).ToList();
        workspace.RenameGroup(group, dialog.GroupName);
        workspace.SetCars(group, cars);
        scope = Scope.Group(group.Name);
        RefreshAll();
    }

    async void DeleteGroup_Click(object sender, RoutedEventArgs e)
    {
        var group = CurrentGroup!;
        if (await ShowAsync(new ContentDialog
        {
            Title = $"Delete the group {group.Name}?", PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Its cars go back to the main bindings and keep their own custom ones. If the group has a profile in iRacing, it stays there until you delete it in iRacing." },
        }) != ContentDialogResult.Primary) return;
        workspace!.DeleteGroup(group);
        RefreshAll();
    }

    void Group_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || workspace is null || scope.Kind != ScopeKind.Car || GroupBox.SelectedIndex < 0) return;
        workspace.MoveCar(scope.Name, GroupBox.SelectedIndex == 0 ? null : workspace.Groups[GroupBox.SelectedIndex - 1]);
        // Not from inside the event: refreshing replaces the list this selection came from.
        DispatcherQueue.TryEnqueue(Edited);
    }

    async void Devices_Click(object sender, RoutedEventArgs e)
    {
        if (workspace is null) return;
        RefreshDevices();
        var use = workspace.DeviceUse();
        var panel = new StackPanel { Spacing = 12, MinWidth = 480 };
        var all = devices.Select(d => (d.Instance, d.Product))
            .Concat(use.Keys.Where(g => !Connected(g)).Select(g => (Instance: g, Product: ProductOf(g)))).ToList();
        foreach (var (g, _) in all)
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"{DeviceName(g)}\n{(Connected(g) ? "Connected" : "Not connected")}  ·  {use.GetValueOrDefault(g)} bindings",
            });
        if (all.Count == 0) panel.Children.Add(new TextBlock { Text = "No game controllers are connected or used." });
        var from = new ComboBox { Header = "Move all bindings from", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = use.Keys.Select(DeviceName).ToList() };
        var to = new ComboBox { Header = "to", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = all.Select(d => DeviceName(d.Instance)).ToList() };
        if (use.Count > 0)
        {
            panel.Children.Add(from);
            panel.Children.Add(to);
            panel.Children.Add(new TextBlock { Text = "This applies to the main bindings, every group and every car. Button numbers stay the same. Bindings that would clash are not moved.", TextWrapping = TextWrapping.Wrap });
        }
        var dialog = new ContentDialog
        {
            Title = "Devices", Content = new ScrollViewer { Content = panel }, PrimaryButtonText = "Move bindings", CloseButtonText = "Close", IsPrimaryButtonEnabled = false,
        };
        void Check(object s, SelectionChangedEventArgs a) => dialog.IsPrimaryButtonEnabled =
            from.SelectedIndex >= 0 && to.SelectedIndex >= 0 && use.Keys.ElementAt(from.SelectedIndex) != all[to.SelectedIndex].Instance;
        from.SelectionChanged += Check;
        to.SelectionChanged += Check;
        if (await ShowAsync(dialog) == ContentDialogResult.Primary)
        {
            var target = all[to.SelectedIndex];
            await MoveBindingsAsync(use.Keys.ElementAt(from.SelectedIndex), target.Instance, target.Product);
        }
        RefreshAll();
    }

    async Task MoveBindingsAsync(Guid from, Guid to, Guid product)
    {
        var clashes = workspace!.FindMoveClashes(from, to);
        if (clashes.Count > 0)
        {
            var list = string.Join("\n", clashes.Select(c =>
                $"{(c.Scope == Scope.Main ? "" : $"{ScopeRow.TitleOf(c.Scope)}: ")}{Controls.Label(c.Control)}  ·  {c.Binding.InputText}  ·  used by {string.Join(", ", c.Others.Select(Controls.Label))}"));
            var dialog = new ContentDialog
            {
                Title = $"{clashes.Count} binding{(clashes.Count == 1 ? "" : "s")} would clash",
                Content = new ScrollViewer { Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                    $"These inputs already do something else on {DeviceName(to)}, so these bindings will stay on the old device:\n\n{list}" } },
                PrimaryButtonText = "Move the others", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            };
            if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;
        }
        int n = workspace.ReplaceDevice(from, to, product);
        Say(InfoBarSeverity.Informational, $"Moved {n} binding{(n == 1 ? "" : "s")}", "Review and save to keep the change."
            + (clashes.Count == 0 ? "" : $" {clashes.Count} stayed on {DeviceName(from)}; bind or clear them yourself."));
    }

    /// <summary>Product GUID of an unplugged device, from a binding that recorded it.</summary>
    Guid ProductOf(Guid g) => workspace!.Names.Select(n => workspace.Get(Scope.Main, n)).FirstOrDefault(b => b.UsesDevice && b.Device == g && b.Product != default)?.Product ?? default;

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        var plan = workspace!.Plan();
        // Cars in a group usually get the same changes, so list those cars together.
        var text = string.Join("\n\n", plan.Where(f => !f.IsCalibration && f.Defaults is null).GroupBy(f => (New: f.Before is null, Changes: f.IsGroupFile ? "Your groups and which cars are in them"
                : f.Changes.Count == 0 ? "    Same as the main bindings, not its group's" : string.Join("\n", f.Changes.Select(c => $"    {Controls.Label(c.Control)}:  {Text(c.Old)}  →  {Text(c.New)}"))))
            .Select(g => g.First().IsGroupFile ? g.Key.Changes
                : $"{(g.Count() > 1 ? $"{g.Count()} profiles: " : "")}{string.Join(", ", g.Select(f => f.Scope == Scope.Main ? $"All cars ({Workspace.MainProfile})" : ScopeRow.TitleOf(f.Scope)))}{(g.Key.New ? " (new profile)" : "")}\n{g.Key.Changes}"));
        if (plan.FirstOrDefault(f => f.Defaults is not null)?.Defaults is { } defaults)
            text += (text == "" ? "" : "\n\n") + string.Join("\n\n", defaults.GroupBy(d => d.Value ?? Workspace.MainProfile, d => CarCatalog.Name(d.Key)).Select(g =>
                $"iRacing will load {g.Key} for {g.Count()} car{(g.Count() == 1 ? "" : "s")}\n    {string.Join(", ", g)}"));
        string Text(Binding b) => b == Binding.None ? "not assigned" : b.Describe(DeviceName);
        var dialog = new ContentDialog
        {
            Title = "Save these changes?",
            Content = new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
            PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
        };
        if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;
        if (Process.GetProcesses().Any(p => p.ProcessName.StartsWith("iRacingSim", StringComparison.OrdinalIgnoreCase)))
        {
            Say(InfoBarSeverity.Warning, "iRacing is running", "Close the sim first; it could overwrite these changes. Nothing was saved.");
            return;
        }
        var backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iRacingControlsEditor", "backups", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"));
        try { Workspace.Commit(plan, backup); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ControlsFileException)
        {
            Say(InfoBarSeverity.Error, "Could not save", ex.Message);
            return;
        }
        if (Load()) Say(InfoBarSeverity.Success, "Saved", Directory.Exists(backup) ? $"The previous files are in {backup}" : "Only new files were created.");
    }

    async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (!HasChanges || await ConfirmDiscardAsync()) Load();
    }

    public async Task<bool> ConfirmDiscardAsync() => await ShowAsync(new ContentDialog
    {
        Title = "Discard unsaved changes?", PrimaryButtonText = "Discard", CloseButtonText = "Keep editing", DefaultButton = ContentDialogButton.Close,
    }) == ContentDialogResult.Primary;

    /// <summary>WinUI allows one dialog at a time.</summary>
    async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        if (dialogOpen) return ContentDialogResult.None;
        dialogOpen = true;
        dialog.XamlRoot = XamlRoot;
        dialog.Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        try { return await dialog.ShowAsync(); }
        finally { dialogOpen = false; }
    }

    void Say(InfoBarSeverity severity, string title, string text) =>
        (Message.Severity, Message.Title, Message.Message, Message.IsOpen) = (severity, title, text, true);
}
