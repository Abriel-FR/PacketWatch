using PacketWatch.Core.Session;
using PacketWatch.Prototype;

return await App.RunAsync(args);

namespace PacketWatch.Prototype
{
    /// <summary>
    /// Lot 5 — prototype console (dossier §10) : valide le moteur Core de bout en bout
    /// (ping, IP source, interface, profil, grille) avant l'interface Avalonia.
    /// Le programme ne se ferme jamais de lui-même : après l'arrêt d'un test, l'utilisateur choisit.
    /// </summary>
    internal static class App
    {
        private enum Phase { Prompt, Starting, Monitoring, Menu }
        private enum Next { NewDestination, Restart, Quit, StartFailed }

        private static volatile Phase _phase = Phase.Prompt;
        private static int _interrupts;
        private static CancellationTokenSource? _startCts;

        public static async Task<int> RunAsync(string[] args)
        {
            var cli = CommandLine.Parse(args);
            Terminal.Init(cli.Plain);
            Console.CancelKeyPress += OnCancelKeyPress;

            try
            {
                if (cli.ShowHelp)
                {
                    Terminal.WriteLine(CommandLine.Usage);
                    return 0;
                }

                Terminal.WriteLine(Terminal.Paint("PacketWatch", Ansi.Bold) + Terminal.Paint(" — prototype console", Ansi.Dim));
                foreach (var warning in cli.Warnings)
                    Terminal.WriteLine(Terminal.Paint($"! {warning}", Ansi.Warning));

                var factory = MonitoringSessionFactoryDefaults.Create();
                string? destination = cli.Destination;
                string? previous = null;

                while (true)
                {
                    if (destination is null)
                    {
                        destination = Prompt(previous);
                        if (destination is null) return 0;
                    }

                    var options = new SessionOptions(destination) { Probe = cli.Probe, Family = cli.Family };
                    var next = await RunSessionAsync(factory, options);
                    if (next != Next.StartFailed) previous = destination;
                    destination = null;

                    switch (next)
                    {
                        case Next.Quit:
                            return 0;
                        case Next.Restart:
                            destination = previous;
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Terminal.WriteLine();
                Terminal.WriteLine(Terminal.Paint($"Erreur inattendue : {ex.Message}", Ansi.Error));
                System.Diagnostics.Trace.TraceError(ex.ToString());
                return 1;
            }
            finally
            {
                Console.CancelKeyPress -= OnCancelKeyPress;
                Terminal.Restore();
            }
        }

        private static async Task<Next> RunSessionAsync(IMonitoringSessionFactory factory, SessionOptions options)
        {
            await using var session = factory.Create(options);

            using (var cts = new CancellationTokenSource())
            {
                Interlocked.Exchange(ref _interrupts, 0);
                _startCts = cts;
                _phase = Phase.Starting;
                Terminal.WriteLine(Terminal.Paint($"Démarrage vers {options.Destination}…", Ansi.Dim));

                StartError error;
                try
                {
                    error = await session.StartAsync(cts.Token);
                }
                finally
                {
                    _startCts = null;
                }

                if (error != StartError.None)
                {
                    Terminal.WriteLine(Terminal.Paint(Text.StartErrorMessage(error, options.Family), Ansi.Error));
                    return Next.StartFailed;
                }
            }

            _phase = Phase.Monitoring;
            Interlocked.Exchange(ref _interrupts, 0);
            await new LiveMonitor(session).RunAsync(() => Interlocked.Exchange(ref _interrupts, 0) > 0);

            return await MenuAsync();
        }

        private static string? Prompt(string? previous)
        {
            _phase = Phase.Prompt;
            Terminal.ShowCursor();
            Terminal.Write(previous is null
                ? "\nDestination (IP ou nom) : "
                : $"\nDestination (IP ou nom) [{previous}] : ");

            string? line = Console.ReadLine();
            if (line is null) return null;

            line = line.Trim();
            return line.Length == 0 && previous is not null ? previous : line;
        }

        private static async Task<Next> MenuAsync()
        {
            _phase = Phase.Menu;
            if (!Terminal.CanReadKeys) return Next.Quit;

            Interlocked.Exchange(ref _interrupts, 0);
            try
            {
                while (Console.KeyAvailable) Console.ReadKey(intercept: true);
            }
            catch (InvalidOperationException)
            {
                return Next.Quit;
            }

            Terminal.WriteLine();
            Terminal.WriteLine("R relancer le même test · N nouvelle destination · Q quitter");

            while (true)
            {
                if (Interlocked.Exchange(ref _interrupts, 0) > 0) return Next.Quit;

                while (Console.KeyAvailable)
                {
                    switch (Console.ReadKey(intercept: true).Key)
                    {
                        case ConsoleKey.R:
                        case ConsoleKey.Enter:
                            return Next.Restart;
                        case ConsoleKey.N:
                            return Next.NewDestination;
                        case ConsoleKey.Q:
                        case ConsoleKey.Escape:
                            return Next.Quit;
                    }
                }

                await Task.Delay(50);
            }
        }

        private static void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
        {
            // Pendant la saisie, Ctrl+C quitte normalement (aucun test en cours).
            if (_phase == Phase.Prompt) return;

            e.Cancel = true;
            Interlocked.Increment(ref _interrupts);
            if (_phase == Phase.Starting)
            {
                try { _startCts?.Cancel(); } catch (ObjectDisposedException) { }
            }
        }
    }
}
