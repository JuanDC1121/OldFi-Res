using System.Windows;
using System.Windows.Threading;
using OldFi.Core.Library;

namespace OldFi;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\OldFi.Player", out bool first);
        if (!first)
        {
            MessageBox.Show("OldFi-Res ya está abierto.", "OldFi-Res", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        DispatcherUnhandledException += OnUnhandled;
        // Se puede abrir con una carpeta: OldFi-Res.exe "G:\Mi música"
        new MainWindow(e.Args.FirstOrDefault(System.IO.Directory.Exists)).Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        SafeFile.Write(System.IO.Path.Combine(Settings.Folder, "error.log"), $"{DateTime.Now:s}\n{e.Exception}");
        MessageBox.Show("Ocurrió un error inesperado:\n" + e.Exception.Message, "OldFi-Res", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
