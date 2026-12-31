using ControlsEditor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ControlsEditor;

/// <summary>Creates a group, or edits the name and cars of an existing one.</summary>
public sealed partial class GroupDialog : ContentDialog
{
    readonly TextBox name = new() { Header = "Name" };
    readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap };
    readonly List<CheckBox> boxes = [];

    public string GroupName => name.Text.Trim();
    public IEnumerable<string> SelectedCars => boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag);

    public GroupDialog(Workspace workspace, CarGroup? group)
    {
        Title = group is null ? "New group" : "Edit group";
        PrimaryButtonText = group is null ? "Create" : "Apply";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        var panel = new StackPanel { Spacing = 12, MinWidth = 460 };

        var suggestions = GroupStore.Suggest(workspace.Cars);
        if (group is null)
        {
            var start = new ComboBox
            {
                Header = "Start from", HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0,
                ItemsSource = new[] { "An empty group" }.Concat(suggestions.Select(s => $"{s.Name} ({s.Cars.Count} cars)")).ToList(),
            };
            start.SelectionChanged += (_, _) =>
            {
                var s = start.SelectedIndex > 0 ? suggestions[start.SelectedIndex - 1] : null;
                name.Text = s?.Name ?? "";
                foreach (var b in boxes) b.IsChecked = s?.Cars.Contains((string)b.Tag) == true;
            };
            panel.Children.Add(start);
            SecondaryButtonText = "Restore defaults";
        }
        name.Text = group?.Name ?? "";
        panel.Children.Add(name);
        panel.Children.Add(problem);

        var list = new StackPanel();
        foreach (var car in workspace.Cars.OrderByDescending(c => group?.Cars.Contains(c) == true).ThenBy(CarCatalog.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var other = workspace.GroupOf(car) is { } g && g != group ? $"  (now in {g.Name})" : "";
            var box = new CheckBox { Content = CarCatalog.Name(car) + other, Tag = car, IsChecked = group?.Cars.Contains(car) == true };
            boxes.Add(box);
            list.Children.Add(box);
        }
        var search = new TextBox { PlaceholderText = "Find a car to add" };
        AutomationProperties.SetName(search, "Find a car to add");
        search.TextChanged += (_, _) =>
        {
            foreach (var b in boxes)
                b.Visibility = $"{b.Content} {b.Tag}".Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        };
        panel.Children.Add(search);
        panel.Children.Add(new ScrollViewer { Content = list, Height = 260 });
        Content = panel;

        void Check()
        {
            var p = workspace.NameProblem(name.Text, group);
            IsPrimaryButtonEnabled = p is null;
            problem.Text = p is not null && name.Text != "" ? p : "";
            problem.Visibility = problem.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }
        name.TextChanged += (_, _) => Check();
        Check();
    }
}
