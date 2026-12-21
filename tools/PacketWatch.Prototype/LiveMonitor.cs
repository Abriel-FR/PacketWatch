using System.Collections.Concurrent;
using System.Text;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Session;

namespace PacketWatch.Prototype;

/// <summary>
/// Affichage d'un test en cours : en-tête, grille, marquages, statistiques et indicateur.
/// Rendu par interrogation (toutes les 100 ms) des lectures thread-safe de la session :
/// aucun affichage depuis les threads des événements.
/// </summary>
internal sealed class LiveMonitor(IMonitoringSession session)
{
    private const int TickMs = 100;
    private const int RuleWidth = 70;

    private readonly GridComposer _grid = new(new SignalClassifier());
    private readonly ConcurrentQueue<string> _errors = new();
    private string? _lastError; // horodatée, affichée dans le bloc d'état
    private int _liveLines;

    /// <summary>Affiche le test jusqu'à son arrêt (touche Q/Échap ou <paramref name="interruptRequested"/>).</summary>
    public async Task RunAsync(Func<bool> interruptRequested)
    {
        var info = session.Info ?? throw new InvalidOperationException("Session non démarrée.");
        Terminal.Write(Header(info));
        session.ErrorOccurred += OnError;
        Terminal.HideCursor();
        try
        {
            Task? stop = null;
            while (true)
            {
                if (stop is null && (interruptRequested() || HandleKeys()))
                    stop = session.StopAsync();

                Render(final: false, stopping: stop is not null);

                if (stop is { IsCompleted: true }) break;
                await Task.Delay(TickMs);
            }

            await stop;
            Render(final: true, stopping: false);
        }
        finally
        {
            session.ErrorOccurred -= OnError;
            Terminal.ShowCursor();
        }
    }

    private void OnError(object? sender, SessionErrorEventArgs e) => _errors.Enqueue(e.Message);

    /// <summary>Retourne vrai si l'arrêt est demandé.</summary>
    private bool HandleKeys()
    {
        if (!Terminal.CanReadKeys) return false;
        try
        {
            while (Console.KeyAvailable)
            {
                switch (Console.ReadKey(intercept: true).Key)
                {
                    case ConsoleKey.P:
                    case ConsoleKey.Spacebar:
                        if (session.State == SessionState.Running) session.Pause();
                        else if (session.State == SessionState.Paused) session.Resume();
                        break;
                    case ConsoleKey.Q:
                    case ConsoleKey.S:
                    case ConsoleKey.Escape:
                        return true;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Pas de console interactive : touches indisponibles.
        }
        return false;
    }

    private void Render(bool final, bool stopping)
    {
        var info = session.Info!;
        var committed = new StringBuilder();
        var live = new StringBuilder();

        while (_errors.TryDequeue(out var message))
            _lastError = $"{Text.Time(DateTimeOffset.Now)}  {message}";

        int liveLines = _grid.Compose(session.Results, session.GetMarkers(), info, final, committed, live);

        if (final)
            committed.Append(Status(info, final: true, stopping: false));
        else if (Terminal.Vt)
        {
            string status = Status(info, final: false, stopping);
            live.Append(status);
            liveLines += CountLines(status);
        }

        var frame = new StringBuilder();
        if (Terminal.Vt && _liveLines > 0)
            frame.Append('\r').Append("\x1b[").Append(_liveLines).Append('A').Append("\x1b[J");
        frame.Append(committed);
        if (Terminal.Vt && !final) frame.Append(live);
        _liveLines = Terminal.Vt && !final ? liveLines : 0;

        if (frame.Length > 0) Terminal.Write(frame.ToString());
    }

    private string Header(SessionInfo o)
    {
        var probe = session.Options.Probe;
        var sb = new StringBuilder();
        string rule = Terminal.Paint(new string('═', RuleWidth), Ansi.Dim);
        sb.Append('\n').Append(rule).Append('\n');
        Field(sb, "Destination", o.Destination);
        Field(sb, "IP cible", o.TargetAddress.ToString());
        Field(sb, "IP source", o.Route?.SourceAddress.ToString() ?? Terminal.Paint("réseau indisponible", Ansi.Warning));
        if (o.Route is not null)
        {
            string iface = Text.Interface(o.Route);
            if (!string.IsNullOrWhiteSpace(o.Route.InterfaceDescription))
                iface += Terminal.Paint($" — {o.Route.InterfaceDescription}", Ansi.Dim);
            Field(sb, "Interface", iface);
        }
        Field(sb, "Profil", $"{o.Profile.DisplayName}   {Text.Legend(o.Profile)}");
        Field(sb, "Intervalle", $"{probe.IntervalMs} ms · timeout {probe.TimeoutMs} ms");
        Field(sb, "Démarré", Text.DateAndTime(o.StartedAt));
        sb.Append(rule).Append('\n');
        return sb.ToString();
    }

    private static void Field(StringBuilder sb, string label, string value) =>
        sb.Append(' ').Append(label.PadRight(12)).Append(": ").Append(value).Append('\n');

    private string Status(SessionInfo info, bool final, bool stopping)
    {
        var s = session.Statistics;
        var sb = new StringBuilder();
        sb.Append(Terminal.Paint(new string('─', RuleWidth), Ansi.Dim)).Append('\n');

        sb.Append($" Envoyés {Text.Count(s.Sent)}   Réponses {Text.Count(s.Received)}   Perdus {Text.Count(s.Lost)}   Perte {Text.Percent(s.LossPercent)} %\n");

        sb.Append(" Latence  ");
        sb.Append(s.Received == 0
            ? "—"
            : $"min {s.MinRttMs} ms   moy {Text.Ms(s.AvgRttMs ?? 0)} ms   max {s.MaxRttMs} ms");
        if (s.WorstLossStreak > 0)
        {
            sb.Append("   Pire série ").Append(s.WorstLossStreak).Append(s.WorstLossStreak > 1 ? " pertes" : " perte");
            if (s.WorstLossStreakStartOffsetMs is int at) sb.Append(" à ").Append(Text.At(info, at));
        }
        sb.Append('\n');

        var (label, code) = Text.Stability(session.Stability);
        sb.Append(' ').Append(Terminal.Paint($" {label} ", code)).Append("   ");
        if (final)
            sb.Append(Terminal.Paint($"Test arrêté · durée {Text.Duration(DateTimeOffset.Now - info.StartedAt)}", Ansi.Dim));
        else if (stopping)
            sb.Append(Terminal.Paint("Arrêt en cours…", Ansi.Dim));
        else if (session.State == SessionState.Paused)
            sb.Append(Terminal.Paint("En pause", Ansi.Warning)).Append(Terminal.Paint(" · P reprendre · Q arrêter", Ansi.Dim));
        else
            sb.Append("En cours").Append(Terminal.Paint(" · P pause · Q arrêter", Ansi.Dim));
        if (info.Route is null && !final)
            sb.Append(Terminal.Paint(" · réseau indisponible", Ansi.Warning));
        sb.Append('\n');

        // Barre d'état (dossier §7) : dernière erreur inattendue, détail dans le journal.
        if (_lastError is not null)
            sb.Append(Terminal.Paint($" ! {_lastError}", Ansi.Warning)).Append('\n');

        return sb.ToString();
    }

    private static int CountLines(string text)
    {
        int n = 0;
        foreach (char c in text) if (c == '\n') n++;
        return n;
    }
}
