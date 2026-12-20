using System.Windows;
using System.Windows.Controls;
using System.IO.Pipes;
using System.Security.Principal;
using System.Globalization;
using System.Windows.Threading;

namespace Litera;

public partial class BooksArt : Viewbox {
    public BooksArt() => InitializeComponent();
}

public class App : Application {
    [STAThread]
    public static void Main(string[] args) {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
        string file = args.Length == 0 ? "" : Path.GetFullPath(args[0]);
        string name = "LiteraDesktop_v1_" + WindowsIdentity.GetCurrent().User?.Value;
        using var guard = new Mutex(true, @"Local\" + name, out bool first);
        if (!first) {
            try {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                pipe.Connect(2500);
                using var writer = new StreamWriter(pipe);
                writer.WriteLine(file);
            }
            catch {
                MessageBox.Show("Литера уже запущена. Откройте книгу в её окне.", "Литера");
            }

            return;
        }

        var app = new App();
        var window = new MainWindow();
        window.Loaded += async (_, _) => await window.Start(file);
        _ = Listen(name, window);
        app.Run(window);
        guard.ReleaseMutex();
    }

    static async Task Listen(string name, MainWindow window) {
        for (;;) {
            try {
                using var server = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync().ConfigureAwait(false);
                using var reader = new StreamReader(server);
                string? path = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                await window.Dispatcher.InvokeAsync(() => window.Receive(path));
            }
            catch (Exception) {
                await Task.Delay(350).ConfigureAwait(false);
            }
        }
    }
}