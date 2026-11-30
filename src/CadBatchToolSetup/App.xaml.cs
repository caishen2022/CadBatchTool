using System;
using System.Linq;
using System.Windows;

namespace CadBatchToolSetup;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var autoUninstall = e.Args.Any(a =>
            string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "-u", StringComparison.OrdinalIgnoreCase));

        var window = new MainWindow(autoUninstall);
        MainWindow = window;
        window.Show();
    }
}
