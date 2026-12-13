using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace Hub.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        using var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Hub.Desktop;component/Mark.xaml")).Stream;
        Mark.Source = (ImageSource)XamlReader.Load(resource);
        StateChanged += (_, _) => Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(8) : new Thickness(0);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); e.Handled = true; }
            if (e.Key == Key.Escape && Search.IsKeyboardFocusWithin) Search.Clear();
        };
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is ShellViewModel vm) vm.PropertyChanged += (_, a) =>
            {
                if (a.PropertyName is "CurrentSection" or "Query" or "StateFilter" or "SortLabel")
                { QuickScroll.ScrollToTop(); Rows.ScrollToTop(); Cards.ScrollToTop(); }
            };
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is ShellViewModel vm)
        {
            if (vm.Busy)
            {
                e.Cancel = true;
                MessageBox.Show(this, "Cancel pending downloads or wait for the installer to finish before closing.", Brand.Name);
            }
            else vm.Shutdown();
        }
        base.OnClosing(e);
    }

    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Exit(object sender, RoutedEventArgs e) => Close();
    private void More(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }
}

public sealed class GridWidth : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture)
    {
        double width = (double)value;
        return width < 1 ? 285d : Math.Floor(width / Math.Max(1, Math.Floor(width / 284)));
    }
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
