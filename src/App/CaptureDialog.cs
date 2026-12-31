using ControlsEditor.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace ControlsEditor;

/// <summary>Waits for a key, button, hat or axis and offers it as the new binding.</summary>
public sealed partial class CaptureDialog : ContentDialog, IDisposable
{
    readonly Workspace workspace;
    readonly Scope scope;
    readonly BindingRow row;
    readonly Func<Guid, string> deviceName;
    readonly InputDevices? inputs;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    readonly TextBlock detected = new() { TextWrapping = TextWrapping.Wrap, FontSize = 20, Text = "Waiting for input…" };
    readonly InfoBar note = new() { IsClosable = false };
    readonly bool axis, button, keyboard;

    public Binding? Result { get; private set; }
    /// <summary>Controls here that already use the chosen input. The primary button takes it from them.</summary>
    public IReadOnlyList<string> Conflicts { get; private set; } = [];

    public CaptureDialog(Workspace workspace, Scope scope, BindingRow row, IntPtr window, Func<Guid, string> deviceName)
    {
        (this.workspace, this.scope, this.row, this.deviceName) = (workspace, scope, row, deviceName);
        axis = workspace.Allows(row.Name, BindingType.Axis);
        button = workspace.Allows(row.Name, BindingType.Button);
        keyboard = workspace.Allows(row.Name, BindingType.Keyboard);
        string problem = "";
        try { inputs = new(window); }
        catch (SharpGen.Runtime.SharpGenException e) { problem = $"Game controllers are unavailable: {e.Message}"; }
        if (inputs?.Count == 0) problem = "No game controllers are connected.";

        var kinds = new[] { keyboard ? "press a key" : null, button ? "press a button" : null, axis ? "move an axis" : null }.OfType<string>().ToList();
        var ask = kinds.Count == 0 ? "This control does not accept keys, buttons or axes."
            : string.Join(", ", kinds[..^1]) + (kinds.Count > 1 ? " or " : "") + kinds[^1] + ".";
        Title = row.Label;
        PrimaryButtonText = "Assign";
        CloseButtonText = "Cancel";
        IsPrimaryButtonEnabled = false;
        var panel = new StackPanel { Spacing = 12, MinWidth = 400 };
        panel.Children.Add(new TextBlock { Text = $"{char.ToUpper(ask[0])}{ask[1..]}"
            + (row.Assigned ? $"\n{row.Label} now uses: {row.BindingText}" : ""), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(detected);
        panel.Children.Add(note);
        if (problem != "") panel.Children.Add(new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap });
        Content = panel;

        // Preview events see keys such as Space and Tab before the dialog's own buttons do.
        PreviewKeyDown += OnKey;
        PreviewKeyUp += (_, e) => e.Handled = e.Key != VirtualKey.Escape;
        timer.Tick += (_, _) => { if (inputs?.Poll(axis, button) is { } b) Found(b); };
        Opened += (_, _) => timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) return;
        e.Handled = true;
        if (!keyboard || e.Key is VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows
            or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu) return;
        if (Keys.FromVirtualKey((int)e.Key) is not { } code)
        {
            Note(InfoBarSeverity.Error, "That key can't be used here", "Its iRacing code is not known yet. Bind it inside iRacing instead.");
            return;
        }
        static uint Mod(VirtualKey k, uint flag) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down) ? flag : 0;
        Found(Binding.ForKey(code, Mod(VirtualKey.Shift, Keys.Shift) | Mod(VirtualKey.Control, Keys.Ctrl) | Mod(VirtualKey.Menu, Keys.Alt)));
    }

    void Found(Binding b)
    {
        Result = b;
        detected.Text = b.Describe(deviceName);
        Conflicts = workspace.Conflicts(scope, row.Name, b);
        var below = workspace.InheritedConflicts(scope, row.Name, b);
        var elsewhere = string.Join("\n", below.Take(4).Select(x => $"{ScopeRow.TitleOf(x.Scope)} uses it for {Names(x.Others)}."))
            + (below.Count > 4 ? $"\nSo do {below.Count - 4} more." : "");
        if (Conflicts.Count > 0) Note(InfoBarSeverity.Warning, $"Already used by {Names(Conflicts)}", elsewhere);
        else if (below.Count > 0) Note(InfoBarSeverity.Warning, "Already used in some cars", elsewhere);
        else Note(InfoBarSeverity.Success, "Not used by anything else", "");
        PrimaryButtonText = Conflicts.Count > 0 ? "Replace" : "Assign";
        SecondaryButtonText = Conflicts.Count > 0 ? "Use for both" : "";
        IsPrimaryButtonEnabled = true;
    }

    static string Names(IEnumerable<string> controls) => string.Join(", ", controls.Select(Controls.Label));

    void Note(InfoBarSeverity severity, string title, string text) =>
        (note.Severity, note.Title, note.Message, note.IsOpen) = (severity, title, text, true);

    public void Dispose()
    {
        timer.Stop();
        inputs?.Dispose();
    }
}
