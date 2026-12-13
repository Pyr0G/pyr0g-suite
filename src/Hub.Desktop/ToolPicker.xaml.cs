using System.IO;
using System.Windows;
using System.Windows.Controls;
using Hub.Core;

namespace Hub.Desktop;

public partial class ToolPicker : Window
{
    private readonly FileInfo[] _tools;

    public ToolPicker(Tool tool, string directory)
    {
        InitializeComponent();
        Heading.Text = tool.Name;
        _tools = Discover(tool, directory);
        Filter();
        Loaded += (_, _) => Query.Focus();
    }

    public static FileInfo[] Discover(Tool tool, string directory) =>
        new DirectoryInfo(directory).EnumerateFiles("*.exe", SearchOption.TopDirectoryOnly)
            .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                (tool.Launch == LaunchKind.Sysinternals || tool.Executables.Contains(f.Name, StringComparer.OrdinalIgnoreCase)))
            .Where(f => !f.Name.EndsWith("64a.exe", StringComparison.OrdinalIgnoreCase))
            .GroupBy(f => System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(f.Name), @"(?:64|-x86)$", ""),
                StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => f.Name.EndsWith("64.exe", StringComparison.OrdinalIgnoreCase))
                          .ThenBy(f => f.Name.Length).First())
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    private void Filter()
    {
        Options.ItemsSource = _tools.Where(f => f.Name.Contains(Query.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        Options.SelectedIndex = 0;
    }

    private void Search(object sender, TextChangedEventArgs e) => Filter();
    private void Open(object sender, RoutedEventArgs e)
    {
        if (Options.SelectedItem is not FileInfo f) return;
        try { Platform.Start(f.FullName); Close(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Brand.Name); }
    }
}
