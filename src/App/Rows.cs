using System.ComponentModel;
using ControlsEditor.Core;
using Microsoft.UI.Xaml;

namespace ControlsEditor;

public abstract class Row : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed() => PropertyChanged?.Invoke(this, new(""));
    protected static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>An entry in the list of things to edit: all cars, a group, or a car.</summary>
public sealed class ScopeRow(Scope scope) : Row
{
    public Scope Scope => scope;
    public string Title => TitleOf(scope);
    public static string TitleOf(Scope s) => s.Kind switch { ScopeKind.Main => "All cars", ScopeKind.Car => CarCatalog.Name(s.Name), _ => s.Name };
    public Visibility GroupIconVisibility => Show(scope.Kind == ScopeKind.Group);
    public override string ToString() => $"{(scope.Kind == ScopeKind.Group ? "Group " : "")}{Title}, {Detail}"; // read out by screen readers
    public string Detail { get; private set; } = "";
    /// <summary>The car's group, so that searching for a group also finds its cars.</summary>
    public string GroupName { get; private set; } = "";
    public bool Matches(string q) => Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
        || scope.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || GroupName.Contains(q, StringComparison.OrdinalIgnoreCase);
    public bool Customized { get; private set; }
    public Visibility DetailVisibility => Show(Detail != "");

    public void Refresh(Workspace w)
    {
        int n = w.OverrideCount(scope);
        var custom = n > 0 ? $"{n} custom binding{(n == 1 ? "" : "s")}" : "";
        var parts = new List<string>();
        switch (scope.Kind)
        {
            case ScopeKind.Main: parts.Add("Main bindings"); break;
            case ScopeKind.Group:
                int cars = w.Groups.First(g => g.Name == scope.Name).Cars.Count;
                parts.AddRange([$"{cars} car{(cars == 1 ? "" : "s")}", w.Unreadable.ContainsKey(scope.Name) ? "Profile could not be read" : custom]);
                break;
            default:
                GroupName = w.GroupOf(scope.Name)?.Name ?? "";
                parts.AddRange(w.Unreadable.ContainsKey(scope.Name) ? ["Profile could not be read"] : [GroupName, custom]);
                break;
        }
        Customized = scope.Kind != ScopeKind.Car || n > 0 || w.Unreadable.ContainsKey(scope.Name);
        Detail = string.Join("  ·  ", parts.Where(p => p != ""));
        Changed();
    }
}

public sealed class BindingRow(string name) : Row
{
    public string Name => name;
    public override string ToString() => $"{Label}, {BindingText}"; // read out by screen readers
    public string Label { get; } = Controls.Label(name);
    public string Category { get; } = Controls.Category(name);
    public Binding Binding { get; private set; } = Binding.None;
    public string BindingText { get; private set; } = "";
    public string Conflict { get; private set; } = "";
    public string Offline { get; private set; } = "";
    public bool Overridden { get; private set; }
    public string OverrideText { get; private set; } = "";
    public string Source { get; private set; } = "";
    public string ResetText { get; private set; } = "Use main";
    public bool CanEdit { get; private set; }

    public bool Assigned => Binding != Binding.None;
    public bool CanClear => CanEdit && Assigned;
    public double TextOpacity => Assigned ? 1 : 0.5;
    public Visibility OverrideVisibility => Show(Overridden);
    public Visibility SourceVisibility => Show(Source != "");
    public Visibility ConflictVisibility => Show(Conflict != "");
    public Visibility OfflineVisibility => Show(Offline != "");
    public string BindName => $"Bind {Label}";
    public string ClearName => $"Clear {Label}";
    public string ResetName => $"Reset {Label}";

    public void Refresh(Workspace w, Scope scope, Func<Guid, string> deviceName, Func<Guid, bool> connected)
    {
        Binding = w.Get(scope, name);
        Overridden = w.IsOverridden(scope, name);
        var group = w.GroupSource(scope, name)?.Name;
        OverrideText = scope.Kind == ScopeKind.Group ? "Custom for this group" : "Custom for this car";
        Source = group is not null && !Overridden ? $"From group {group}" : "";
        ResetText = group is null ? "Use main" : "Use group";
        CanEdit = w.CanEdit(scope, name);
        BindingText = !CanEdit ? "Not in this profile" : Assigned ? Binding.Describe(deviceName) : "Not assigned";
        var others = w.Conflicts(scope, name, Binding);
        Conflict = others.Count == 0 ? "" : "Also used by " + string.Join(", ", others.Select(Controls.Label));
        Offline = Binding.UsesDevice && !connected(Binding.Device) ? "Device not connected" : "";
        Changed();
    }
}
