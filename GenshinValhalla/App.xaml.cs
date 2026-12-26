using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace GenshinValhalla;

public partial class App : Application
{
    private MainWindow? window;

    public App()
    {
        UnhandledException += (_,args) => RecordFailure(args.Exception);
        InitializeComponent();
    }

    private static void RecordFailure(Exception error)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(Storage.PathFor("startup.log"), $"{DateTime.Now:u} {error.GetType().Name} {error.Message}\n{error.StackTrace}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var instance = AppInstance.FindOrRegisterForKey("GenshinValhalla.Desktop");
        if (!instance.IsCurrent)
        {
            Task.Run(async () => await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs())).GetAwaiter().GetResult();
            Exit();
            return;
        }
        try { window = new MainWindow(); }
        catch (Exception error) { RecordFailure(error); throw; }
        instance.Activated += (_, activation) => window.DispatcherQueue.TryEnqueue(() =>
        {
            var arguments = activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch
                ? launch.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            _ = window.HandleCommandAsync(arguments);
        });
        _ = window.HandleCommandAsync(Environment.GetCommandLineArgs().Skip(1));
    }
}
