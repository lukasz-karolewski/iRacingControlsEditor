using System.Diagnostics;
using ControlsEditor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ControlsEditor;

public sealed partial class MainPage : Page
{
    static readonly string[] ShowOptions = ["All controls", "Assigned", "Not assigned", "Custom for this car", "Conflicts", "Device not connected"];

    readonly string folder;
    readonly IntPtr window;
    Workspace? workspace;
    IReadOnlyList<InputDevice> devices = [];
    Dictionary<Guid, string> knownNames = [];
    List<CarRow> cars = [];
    List<BindingRow> rows = [];
    string? car;
    bool loading, dialogOpen;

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
            SaveButton.IsEnabled = false;
            return false;
        }
        Message.IsOpen = false;
        knownNames = JoyCalib.ReadNames(folder);
        RefreshDevices();
        cars = [new CarRow(null), .. workspace.Cars.Select(c => new CarRow(c))];
        rows = [.. workspace.Names.Select(n => new BindingRow(n))];
        if (car is not null && !workspace.Cars.Contains(car)) car = null;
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
        foreach (var c in cars) c.Refresh(workspace);
        foreach (var r in rows) r.Refresh(workspace, car, DeviceName, Connected);
        ApplyCarFilter();
        ApplyFilter();
        RefreshStatus();
    }

    void RefreshStatus()
    {
        var plan = workspace!.Plan();
        SaveButton.IsEnabled = plan.Count > 0;
        ReloadButton.Content = plan.Count > 0 ? "Discard changes" : "Reload";
        Status.Text = plan.Count == 0 ? "No unsaved changes" : $"Unsaved changes in {plan.Count} file{(plan.Count == 1 ? "" : "s")}";
        Heading.Text = car ?? "All cars";
        Subheading.Text = car is null ? "These bindings apply to every car, except where a car has its own."
            : workspace.Unreadable.TryGetValue(car, out var why) ? $"This car's file could not be read and will not be changed: {why}"
            : "Changes here apply to this car only. Everything else follows the main bindings.";
    }

    /// <summary>After an edit: update in place, so the list keeps its scroll position.</summary>
    void Edited()
    {
        cars.FirstOrDefault(c => c.Car == car)?.Refresh(workspace!);
        foreach (var r in rows) r.Refresh(workspace!, car, DeviceName, Connected);
        RefreshStatus();
    }

    void ApplyCarFilter()
    {
        loading = true;
        var q = CarSearch.Text.Trim();
        var shown = cars.Where(c => c.Car is null || c.Car == car
            || c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) && (CustomOnly.IsChecked != true || c.Customized)).ToList();
        CarList.ItemsSource = shown;
        CarList.SelectedItem = shown.First(c => c.Car == car);
        loading = false;
    }

    void ApplyFilter()
    {
        var q = Search.Text.Trim();
        var category = CategoryBox.SelectedIndex > 0 ? (string)CategoryBox.SelectedItem : null;
        BindingList.ItemsSource = rows.Where(r =>
            (category is null || r.Category == category)
            && (r.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.Assigned && r.BindingText.Contains(q, StringComparison.OrdinalIgnoreCase))
            && ShowBox.SelectedIndex switch
            {
                1 => r.Assigned, 2 => !r.Assigned, 3 => r.Overridden, 4 => r.Conflict != "", 5 => r.Offline != "", _ => true,
            }).ToList();
    }

    void CarFilter_Changed(object sender, RoutedEventArgs e) { if (!loading && workspace is not null) ApplyCarFilter(); }
    void Filter_Changed(object sender, RoutedEventArgs e) { if (!loading) ApplyFilter(); }

    void Car_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || workspace is null || CarList.SelectedItem is not CarRow row) return;
        car = row.Car;
        foreach (var r in rows) r.Refresh(workspace, car, DeviceName, Connected);
        ApplyFilter();
        RefreshStatus();
    }

    static BindingRow RowOf(object sender) => (BindingRow)((FrameworkElement)sender).Tag;

    void Clear_Click(object sender, RoutedEventArgs e) => Try(() => workspace!.Set(car, RowOf(sender).Name, Binding.None));
    void Reset_Click(object sender, RoutedEventArgs e) => Try(() => workspace!.Reset(car!, RowOf(sender).Name));

    async void Bind_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        using var dialog = new CaptureDialog(workspace!, car, row, window, DeviceName);
        if (await ShowAsync(dialog) == ContentDialogResult.Primary && dialog.Result is { } b)
        {
            RefreshDevices();
            Try(() => workspace!.Set(car, row.Name, b));
        }
    }

    void Try(Action edit)
    {
        try { edit(); Edited(); }
        catch (ControlsFileException e) { Say(InfoBarSeverity.Error, "Not changed", e.Message); }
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
            panel.Children.Add(new TextBlock { Text = "This applies to the main bindings and every car. Button numbers stay the same.", TextWrapping = TextWrapping.Wrap });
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
            int n = workspace.ReplaceDevice(use.Keys.ElementAt(from.SelectedIndex), target.Instance, target.Product);
            Say(InfoBarSeverity.Informational, $"Moved {n} binding{(n == 1 ? "" : "s")}", "Review and save to keep the change.");
        }
        RefreshAll();
    }

    /// <summary>Product GUID of an unplugged device, from a binding that recorded it.</summary>
    Guid ProductOf(Guid g) => workspace!.Names.Select(n => workspace.Get(null, n)).FirstOrDefault(b => b.UsesDevice && b.Device == g && b.Product != default)?.Product ?? default;

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        var plan = workspace!.Plan();
        var text = string.Join("\n\n", plan.Select(f =>
            $"{f.Car ?? "All cars"}{(f.Before is null ? " (new file)" : "")}\n" + string.Join("\n", f.Changes.Select(c =>
                $"    {Controls.Label(c.Control)}:  {Text(c.Old)}  →  {Text(c.New)}"))));
        string Text(Binding b) => b == Binding.None ? "not assigned" : b.Describe(DeviceName);
        var dialog = new ContentDialog
        {
            Title = $"Save {plan.Count} file{(plan.Count == 1 ? "" : "s")}?",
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
        if (Load()) Say(InfoBarSeverity.Success, "Saved", Directory.Exists(backup) ? $"The previous files are in {backup}" : "New car files were created.");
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
