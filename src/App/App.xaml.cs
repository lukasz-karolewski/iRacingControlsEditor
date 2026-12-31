using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ControlsEditor;

public partial class App : Application
{
    Window? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs e)
    {
        // Optional: --folder <path> to edit a different iRacing folder.
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "--folder");
        var folder = i > 0 && i + 1 < args.Length ? args[i + 1]
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing");

        window = new Window { Title = "iRacing Controls Editor", SystemBackdrop = new MicaBackdrop() };
        var page = new MainPage(folder, WinRT.Interop.WindowNative.GetWindowHandle(window));
        window.Content = page;
        window.AppWindow.Resize(new(1500, 1000));
        window.AppWindow.Closing += async (_, args) =>
        {
            if (!page.HasChanges) return;
            args.Cancel = true;
            if (await page.ConfirmDiscardAsync()) window.Close();
        };
        window.Activate();
    }
}
