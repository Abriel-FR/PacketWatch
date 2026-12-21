using System.Diagnostics;
using Avalonia;
using PacketWatch.App.Diagnostics;

namespace PacketWatch.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // §7 : journal technique local, branché avant tout le reste pour ne rien perdre du démarrage.
        FileLog.Initialize(args: args);

        // Filets de sécurité hors thread UI (celui du thread UI est posé dans App, où le dispatcher existe).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            FileLog.Write(TraceEventType.Critical,
                $"Exception non interceptée{(e.IsTerminating ? " (arrêt du programme)" : "")} : {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            if (!FileLog.WasReported(e.Exception)) FileLog.Error("Tâche en échec non observée", e.Exception);
            e.SetObserved();
        };

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            FileLog.Write(TraceEventType.Critical, $"Arrêt sur erreur : {ex}");
            FatalErrorBox.Show(
                "PacketWatch a rencontré une erreur et doit se fermer." + Environment.NewLine + Environment.NewLine +
                (FileLog.IsEnabled
                    ? "Détails techniques dans le journal :" + Environment.NewLine + FileLog.CurrentFile
                    : "Le journal technique n'a pas pu être écrit."));
            return 1;
        }
        finally
        {
            FileLog.Shutdown();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
