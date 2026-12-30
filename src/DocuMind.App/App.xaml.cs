using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using DocuMind.App.Services;
using DocuMind.Core.Common;

namespace DocuMind.App;

public partial class App : Application
{
    private static readonly string PipeName = "DocuMind-" + Environment.UserName;
    private Mutex? _single;
    private readonly CancellationTokenSource _exit = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = tr;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("tr-TR")));

        var selfTest = e.Args is ["--self-test", _, _, ..];
        var files = selfTest ? [] : e.Args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
        if (!selfTest)
        {
            _single = new Mutex(true, "Local\\" + PipeName, out var first);
            if (!first && HandOver(files))
            {
                Shutdown();
                return;
            }
        }

        DispatcherUnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += (_, a) => { Log.Error("Arka plan görevi hatası", a.Exception); a.SetObserved(); };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { if (a.ExceptionObject is Exception x) Log.Error("Beklenmeyen kapanma", x); };

        try { Hub.Start(); }
        catch (Exception x)
        {
            Log.Error("Başlatma hatası", x);
            MessageBox.Show("DocuMind başlatılamadı.\n\n" + ErrorText.Describe(x), "DocuMind", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (selfTest) { _ = new SelfTest(window, e.Args[1], e.Args[2]).RunAsync(); return; }

        _ = ListenAsync();
        window.OpenAtStart(files);
        // Housekeeping waits until the window is up, so it never slows the start down.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Task.Run(() =>
        {
            Log.DeleteOldLogs();
            if (Hub.Store.CleanTempOnStart) TempFiles.CleanLeftovers();
        }));
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Arayüz hatası", e.Exception);
        e.Handled = true;
        if (MainWindow is MainWindow { IsLoaded: true }) Ui.Error(ErrorText.Describe(e.Exception));
    }

    /// <summary>A second start passes its files to the window that is already open.</summary>
    private static bool HandOver(string[] files)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            using var w = new StreamWriter(pipe);
            foreach (var f in files) w.WriteLine(f);
            return true;
        }
        catch (Exception x) when (x is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task ListenAsync()
    {
        while (!_exit.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_exit.Token);
                using var r = new StreamReader(pipe);
                var files = new List<string>();
                while (await r.ReadLineAsync(_exit.Token) is { } line && files.Count < 50)
                    if (File.Exists(line)) files.Add(line);
                ((MainWindow)MainWindow!).Activate(files);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Tek örnek kanalı dinlenemedi.", x);
                return;
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exit.Cancel();
        TempFiles.EndSession();
        _single?.Dispose();
        base.OnExit(e);
    }
}
