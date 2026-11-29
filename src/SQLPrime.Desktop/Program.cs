using System.Windows;

namespace SQLPrime.Desktop;

/// <summary>Explicit WPF entry point to keep startup independent of generated XAML Main methods.</summary>
internal static class Program
{
    [STAThread]
    public static void Main()
    {
        var application = new App();
        application.Run(new MainWindow());
    }
}
