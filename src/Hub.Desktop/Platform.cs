using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hub.Core;
using Hub.Windows;
using Microsoft.Win32;

namespace Hub.Desktop;

public static class Platform
{
    public static bool Confirm(string message, string? title = null) =>
        MessageBox.Show(Application.Current.MainWindow, message, title ?? Brand.Name,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public static Task<bool> Consent(string message) =>
        Application.Current.Dispatcher.InvokeAsync(() => Confirm(message, "Review agreement")).Task;

    public static void Website(Tool tool) =>
        Process.Start(new ProcessStartInfo(tool.Website) { UseShellExecute = true });

    public static string? Locate(Tool tool)
    {
        var dialog = new OpenFileDialog
        {
            CheckFileExists = true, Multiselect = false,
            Title = $"Locate {tool.Name}  ·  {string.Join(", ", tool.Executables)}",
            Filter = "Programs (*.exe)|*.exe"
        };
        if (dialog.ShowDialog(Application.Current.MainWindow) != true) return null;
        if (!Matches(tool, dialog.FileName))
            throw new InvalidOperationException("Choose the program executable. Expected " + string.Join(" or ", tool.Executables) + ".");
        return dialog.FileName;
    }

    public static bool Matches(Tool tool, string? path) => WindowsDetector.Inspect(tool, path) != null;

    public static void Launch(Tool tool, string path)
    {
        if (!Matches(tool, path)) throw new FileNotFoundException("The selected program has moved. Locate it again.");
        var directory = Path.GetDirectoryName(path)!;
        if (tool.Launch is LaunchKind.Sysinternals or LaunchKind.Amd)
        {
            var picker = new ToolPicker(tool, directory) { Owner = Application.Current.MainWindow };
            picker.ShowDialog();
        }
        else Start(path);
    }

    public static void Start(string path)
    {
        if (!File.Exists(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("The selected program could not be found.");
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) });
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr large, IntPtr small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    public static ImageSource? Icon(string? path)
    {
        if (path == null || !File.Exists(path) || ExtractIconEx(path, 0, out var handle, IntPtr.Zero, 1) != 1 || handle == IntPtr.Zero)
            return null;
        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        finally { DestroyIcon(handle); }
    }
}
