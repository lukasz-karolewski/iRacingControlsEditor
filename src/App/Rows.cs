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

/// <summary>An entry in the car list. A null car is the main file.</summary>
public sealed class CarRow(string? car) : Row
{
    public string? Car => car;
    public string Title => car ?? "All cars";
    public override string ToString() => Title; // read out by screen readers
    public string Detail { get; private set; } = "";
    public bool Customized { get; private set; }
    public Visibility DetailVisibility => Show(Detail != "");

    public void Refresh(Workspace w)
    {
        int n = car is null ? 0 : w.OverrideCount(car);
        Customized = car is null || n > 0 || w.Unreadable.ContainsKey(car);
        Detail = car is null ? "Main bindings" : w.Unreadable.ContainsKey(car) ? "File could not be read"
            : n > 0 ? $"{n} custom binding{(n == 1 ? "" : "s")}" : w.HasFile(car) ? "Has a file, same as main" : "";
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
    public bool CanEdit { get; private set; }

    public bool Assigned => Binding != Binding.None;
    public bool CanClear => CanEdit && Assigned;
    public double TextOpacity => Assigned ? 1 : 0.5;
    public Visibility OverrideVisibility => Show(Overridden);
    public Visibility ConflictVisibility => Show(Conflict != "");
    public Visibility OfflineVisibility => Show(Offline != "");
    public string BindName => $"Bind {Label}";
    public string ClearName => $"Clear {Label}";
    public string ResetName => $"Reset {Label} to main";

    public void Refresh(Workspace w, string? car, Func<Guid, string> deviceName, Func<Guid, bool> connected)
    {
        Binding = w.Get(car, name);
        Overridden = w.IsOverridden(car, name);
        CanEdit = w.CanEdit(car, name);
        BindingText = !CanEdit ? "Not in this car's file" : Assigned ? Binding.Describe(deviceName) : "Not assigned";
        var others = w.Conflicts(car, name, Binding);
        Conflict = others.Count == 0 ? "" : "Also used by " + string.Join(", ", others.Select(Controls.Label));
        Offline = Binding.UsesDevice && !connected(Binding.Device) ? "Device not connected" : "";
        Changed();
    }
}
