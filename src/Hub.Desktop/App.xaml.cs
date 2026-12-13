using System.Windows;

namespace Hub.Desktop;

public partial class App : Application
{
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = new Mutex(true, @"Local\Pyr0G.UtilityHub", out var created);
        if (!created) { Shutdown(); return; }
        try
        {
            var model = new ShellViewModel(new(Storage.DefaultRoot));
            var window = new MainWindow { DataContext = model };
            MainWindow = window;
            window.Loaded += async (_, _) => await model.LoadAsync();
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
