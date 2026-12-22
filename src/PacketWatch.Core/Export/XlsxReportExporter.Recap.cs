using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    /// <summary>Noms des onglets, dans l'ordre du classeur.</summary>
    public static string RecapSheet => Lang.T("Récap", "Summary");
    public static string PathSheet => Lang.T("Chemin réseau", "Network path");
    public static string NearbySheet => Lang.T("Réseaux à proximité", "Nearby networks");
    public static string DataSheet => Lang.T("Données", "Data");

    /// <summary>Dernière colonne de la grille : A (heure) + 60 cases + 5 séparateurs.</summary>
    internal const int GridLastColumn = 1 + GridSymbols + GridSymbols / GridGroup - 1;

    /// <summary>Colonne « Origine » de la liste des événements (lot 31) : juste après la grille.</summary>
    internal const int OriginColumn = GridLastColumn + 1;

    /// <summary>Valeurs numériques et dates de l'en-tête : cellule fusionnée B:K (un groupe de cases).</summary>
    private const int ValueFirstColumn = 2;
    private const int ValueLastColumn = 1 + GridGroup;

    /// <summary>Colonne (1-based) de la case <paramref name="index"/> d'une ligne de grille (0 à 59).</summary>
    internal static int GridColumn(int index) => 2 + index + index / GridGroup;

    private static XlsxSheetOptions RecapOptions()
    {
        var cols = new List<XlsxColumn> { new(1, 22) };
        for (var g = 0; g < GridSymbols / GridGroup; g++)
        {
            var first = GridColumn(g * GridGroup);
            cols.Add(new XlsxColumn(first, first + GridGroup - 1, 2.7));
            if (g < GridSymbols / GridGroup - 1) cols.Add(new XlsxColumn(first + GridGroup, 0.9));
        }

        cols.Add(new XlsxColumn(OriginColumn, 11));
        return new XlsxSheetOptions { Columns = cols, ShowGridLines = false, TabColor = XlsxColors.Good };
    }

    private void WriteRecap(XlsxWriter w, ReportContext ctx, RowCounter counter)
    {
        var sheet = w.AddSheet(RecapSheet, RecapOptions());
        var src = ctx.Source;
        var info = src.Info;
        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), ctx.Zone);

        sheet.BeginRow(22).String(Lang.T("PacketWatch — Rapport de test", "PacketWatch — Test report"), XlsxStyle.Title);
        sheet.BeginRow().String(Lang.T($"Exporté le {now.ToString("dd/MM/yyyy HH:mm:ss", ReportFormat.Culture)} · PacketWatch {_version}",
            $"Exported on {now.ToString(ReportFormat.DatePattern + " HH:mm:ss", ReportFormat.Culture)} · PacketWatch {_version}")
                                + (ctx.Machine.Length > 0 ? Lang.T($" · poste {ctx.Machine}",
                                    $" · computer {ctx.Machine}") : ""), XlsxStyle.Muted);
        sheet.SkipRows(1);
        counter.Add(3);

        // ── Test ──
        Section(sheet, "Test", counter);
        Text(sheet, "Destination", info.Destination, counter);
        Text(sheet, Lang.T("IP cible", "Target IP"), info.TargetAddress.ToString(), counter);
        if (info.Route is { } route)
        {
            Text(sheet, Lang.T("IP source", "Source IP"), route.SourceAddress.ToString(), counter);
            var desc = string.IsNullOrWhiteSpace(route.InterfaceDescription)
                       || string.Equals(route.InterfaceDescription, route.InterfaceName, StringComparison.OrdinalIgnoreCase)
                ? "" : $" — {route.InterfaceDescription}";
            Text(sheet, "Interface", ReportFormat.InterfaceLabel(route) + desc, counter);
        }
        else
        {
            Text(sheet, Lang.T("IP source", "Source IP"), Lang.T("Réseau indisponible", "Network unavailable"), counter);
            Text(sheet, "Interface", ReportFormat.None, counter);
        }

        Text(sheet, Lang.T("Carte", "Network card"), CardText(info), counter);

        var profile = ctx.Profile;
        Text(sheet, Lang.T("Profil", "Profile"), Lang.T($"{profile.DisplayName} (bon < {profile.MediumFromMs} ms, mauvais ≥ {profile.BadFromMs} ms)", $"{profile.DisplayName} (good < {profile.MediumFromMs} ms, poor ≥ {profile.BadFromMs} ms)"), counter);
        Text(sheet, Lang.T("Intervalle", "Interval"), IntervalText(ctx), counter);
        DateValue(sheet, Lang.T("Début", "Start"), ctx.Local(0), counter);
        DateValue(sheet, src.State is SessionState.Running or SessionState.Paused or SessionState.Starting ? Lang.T("Fin (instantané)", "End (snapshot)") : Lang.T("Fin", "End"),
                  ctx.Local(src.CapturedOffsetMs), counter);
        Value(sheet, Lang.T("Durée", "Duration"), s => s.Duration(TimeSpan.FromMilliseconds(src.CapturedOffsetMs)), counter,
              ReportFormat.Duration(src.CapturedOffsetMs));
        Text(sheet, Lang.T("État", "Status"), StateText(src.State), counter);
        if (ctx.IsPartial)
        {
            Text(sheet, Lang.T("Période exportée", "Exported period"),
                 $"{ctx.Clock(ctx.PeriodStartMs)} → {ctx.Clock(ctx.PeriodEndMs)} ({ReportFormat.Duration(ctx.PeriodEndMs - ctx.PeriodStartMs)})",
                 counter);
        }

        Text(sheet, "Version", _version.Length > 0 ? $"PacketWatch {_version}" : "PacketWatch", counter);
        Text(sheet, Lang.T("Poste", "Computer"), ctx.Machine.Length > 0 ? ctx.Machine : ReportFormat.None, counter);
        sheet.SkipRows(1);
        counter.Add();

        // ── Mesures ──
        var st = ctx.Stats();
        Section(sheet, Lang.T("Mesures", "Measurements"), counter, ctx.IsPartial ? Lang.T("sur la période exportée", "over the exported period") : null);
        Value(sheet, Lang.T("Paquets envoyés", "Packets sent"), s => s.Number(st.Sent, XlsxStyle.Integer), counter);
        Value(sheet, Lang.T("Réponses", "Replies"), s => s.Number(st.Received, XlsxStyle.Integer), counter);
        Value(sheet, Lang.T("Perdus", "Lost"), s => s.Number(st.Lost, XlsxStyle.Integer), counter);
        Value(sheet, Lang.T("Taux de perte", "Loss rate"), s => s.Number(st.LossPercent / 100, XlsxStyle.Percent2), counter);
        Value(sheet, Lang.T("Latence min (ms)",
            "Min latency (ms)"), s => s.Number(st.Min, XlsxStyle.Integer), counter, st.Min is null ? ReportFormat.None : null);
        Value(sheet, Lang.T("Latence moyenne (ms)",
            "Average latency (ms)"), s => s.Number(st.Avg, XlsxStyle.Decimal1), counter, st.Avg is null ? ReportFormat.None : null);
        Value(sheet, Lang.T("Latence max (ms)",
            "Max latency (ms)"), s => s.Number(st.Max, XlsxStyle.Integer), counter, st.Max is null ? ReportFormat.None : null);
        Value(sheet, Lang.T("Gigue (ms)",
            "Jitter (ms)"), s => s.Number(st.Jitter, XlsxStyle.Decimal1), counter, st.Jitter is null ? ReportFormat.None : null);
        Value(sheet, Lang.T("Pire série de pertes", "Worst loss streak"), s => s.Number(st.WorstStreak, XlsxStyle.Integer), counter,
              st.WorstStreakOffsetMs is { } wo ? Lang.T($"à {ctx.Clock(wo)}", $"at {ctx.Clock(wo)}") : null);
        sheet.SkipRows(1);
        counter.Add();

        // ── Indicateur ──
        Section(sheet, Lang.T("Indicateur de stabilité", "Stability indicator"), counter, Lang.T("à l'instant de l'export, fenêtre glissante", "at export time, sliding window"));
        var window = StabilityExplanation.Analyze(src.Results, src.PingCount, profile, _classifier, _thresholds);
        var correlation = src.Host?.Correlation;
        var detail = StabilityExplanation.Detail(src.Stability, window, profile, _thresholds, ctx.IntervalMs, correlation);
        sheet.BeginRow().String(Lang.T("État",
            "Status")).String(ReportFormat.StabilityLabel(src.Stability), StabilityStyle(src.Stability));
        counter.Add();
        if (detail.Length > 0)
        {
            sheet.BeginRow().String(Lang.T("Explication", "Explanation")).String(detail);
            counter.Add();
        }

        foreach (var line in StabilityExplanation.Figures(window, profile, _thresholds, ctx.IntervalMs, src.State))
        {
            sheet.BeginRow().SkipCells(1).String(line);
            counter.Add();
        }

        // Cause probable du poste (lot 31, texte de StabilityExplanation) : « Cause probable : lien réseau » puis le bilan des séries.
        var cause = StabilityExplanation.ProbableCause(correlation, src.Options?.Host);
        for (var i = 0; i < cause.Count; i++)
        {
            var row = sheet.BeginRow();
            if (i == 0) row.String(Lang.T("Cause (poste)", "Cause (computer)")).String(cause[i], XlsxStyle.BadText);
            else row.SkipCells(1).String(cause[i]);
            counter.Add();
        }

        sheet.BeginRow().String(Lang.T("Règles", "Rules"), XlsxStyle.Muted);
        var firstRule = true;
        foreach (var rule in StabilityExplanation.Rules(_thresholds))
        {
            if (!firstRule) sheet.BeginRow().SkipCells(1);
            sheet.String(rule, XlsxStyle.Muted);
            firstRule = false;
            counter.Add();
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Événements ──
        var events = ctx.Events();
        Section(sheet, Lang.T("Événements", "Events"), counter, Lang.T("pauses, coupures, réseau, changements de chemin, poste", "pauses, outages, network, path changes, computer"));
        sheet.BeginRow().String(Lang.T("Heure", "Time"), XlsxStyle.Header).String(Lang.T("Événement", "Event"), XlsxStyle.Header);
        for (var c = 3; c <= GridLastColumn; c++) sheet.Blank(XlsxStyle.Header);
        sheet.Merge(sheet.Row, 2, sheet.Row, GridLastColumn);
        sheet.String(Lang.T("Origine", "Source"), XlsxStyle.Header);
        counter.Add();
        if (events.Count == 0)
        {
            sheet.BeginRow().SkipCells(1).String(Lang.T("Aucun événement sur la période.",
                "No event over the period."), XlsxStyle.Muted);
            counter.Add();
        }

        for (var i = 0; i < events.Count && i < MaxListedEvents; i++)
        {
            var e = events[i];
            sheet.BeginRow().Date(ctx.Local(e.OffsetMs), XlsxStyle.Time).String(e.Label);
            sheet.SkipCells(OriginColumn - 1 - sheet.Column).String(ExportNames.Origin(e.Origin));
            counter.Add();
        }

        if (events.Count > MaxListedEvents)
        {
            sheet.BeginRow().SkipCells(1)
                 .String(Lang.T($"… et {events.Count - MaxListedEvents} autres événements (détail dans l'onglet « Données »).",
                     $"… and {events.Count - MaxListedEvents} more events (details in the “Data” sheet)."), XlsxStyle.Muted);
            counter.Add();
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Grille ──
        WriteGrid(sheet, ctx, counter);
    }

    private void WriteGrid(XlsxSheet sheet, ReportContext ctx, RowCounter counter)
    {
        var src = ctx.Source;
        Section(sheet, Lang.T("Grille", "Grid"), counter,
            Lang.T($"1 case = 1 ping, 1 ligne = {ReportFormat.Duration(GridSymbols * ctx.IntervalMs)}, heure de début de ligne en colonne A",
                $"1 cell = 1 ping, 1 row = {ReportFormat.Duration(GridSymbols * ctx.IntervalMs)}, row start time in column A"));

        // Légende : une entrée au début de chaque groupe.
        var profile = ctx.Profile;
        (XlsxStyle Style, string Symbol, string Text)[] legend =
        [
            (XlsxStyle.Good, SignalSymbols.Bar.ToString(), Lang.T($"bon < {profile.MediumFromMs} ms",
                $"good < {profile.MediumFromMs} ms")),
            (XlsxStyle.Medium, SignalSymbols.Bar.ToString(), Lang.T($"moyen < {profile.BadFromMs} ms",
                $"fair < {profile.BadFromMs} ms")),
            (XlsxStyle.Bad, SignalSymbols.Bar.ToString(), Lang.T($"mauvais ≥ {profile.BadFromMs} ms",
                $"poor ≥ {profile.BadFromMs} ms")),
            (XlsxStyle.Lost, SignalSymbols.Bar.ToString(), Lang.T("perdu", "lost")),
            (XlsxStyle.GapLabel, "", Lang.T("pause / événement", "pause / event")),
            (XlsxStyle.Default, "", Lang.T("case vide : en attente", "empty cell: pending")),
        ];
        sheet.BeginRow().String(Lang.T("Légende", "Legend"), XlsxStyle.Muted);
        var col = 2;
        for (var i = 0; i < legend.Length; i++)
        {
            var (style, symbol, text) = legend[i];
            var target = GridColumn(i * GridGroup);
            sheet.SkipCells(target - col);
            if (style == XlsxStyle.Default) sheet.SkipCells(1);
            else if (symbol.Length == 0) sheet.Blank(style);
            else sheet.String(symbol, style);
            sheet.String(text, XlsxStyle.Muted);
            col = target + 2;
        }

        counter.Add();

        // Lot 31 : marquages du poste en bleu, entrée de légende seulement s'il y en a sur la période.
        if (ctx.HostMarkersInPeriod() > 0)
        {
            sheet.BeginRow().SkipCells(GridColumn(0) - 1).Blank(XlsxStyle.HostLabel).String(Lang.T("événement du poste",
                "computer event"), XlsxStyle.Muted);
            counter.Add();
        }

        // Règle : décalage du début de chaque groupe.
        sheet.BeginRow().String(Lang.T("Début de ligne", "Row start"), XlsxStyle.Header);
        col = 2;
        for (var g = 0; g < GridSymbols / GridGroup; g++)
        {
            var target = GridColumn(g * GridGroup);
            sheet.SkipCells(target - col);
            sheet.String(RulerLabel(g, ctx.IntervalMs), XlsxStyle.Muted);
            col = target + 1;
        }

        counter.Add();

        var markers = src.Markers;
        var rowBuffer = new ProbeResult[GridSymbols];
        var rowLength = 0;

        void FlushRow()
        {
            if (rowLength == 0) return;
            sheet.BeginRow().Date(ctx.Local(rowBuffer[0].OffsetMs), XlsxStyle.Time);
            for (var k = 0; k < rowLength; k++)
            {
                if (k > 0 && k % GridGroup == 0) sheet.SkipCells(1);
                var level = _classifier.Classify(rowBuffer[k], profile);
                if (level == SignalLevel.Pending) sheet.SkipCells(1);
                else sheet.String(SignalSymbols.ToChar(level).ToString(), XlsxStyles.ForLevel(level));
            }

            rowLength = 0;
            counter.Add();
        }

        void MarkerRow(int index)
        {
            var m = markers[index];
            var style = m.Kind == MarkerKind.HostEvent ? XlsxStyle.HostLabel : XlsxStyle.GapLabel;
            sheet.BeginRow().Date(ctx.Local(m.OffsetMs), XlsxStyle.Time).String(ctx.MarkerText(index), style);
            for (var c = 3; c <= GridLastColumn; c++) sheet.Blank(style);
            sheet.Merge(sheet.Row, 2, sheet.Row, GridLastColumn);
            counter.Add();
        }

        var mi = ctx.MarkerStart;
        var seq = ctx.SeqStart;
        var buffer = new ProbeResult[Block];
        while (true)
        {
            var next = mi < ctx.MarkerEnd ? Math.Clamp(markers[mi].BeforeSequence, seq, ctx.SeqEnd) : ctx.SeqEnd;
            while (seq < next)
            {
                var n = src.Results.CopyTo(seq, buffer.AsSpan(0, Math.Min(Block, next - seq)));
                if (n == 0)
                {
                    seq = next;
                    break;
                }

                for (var i = 0; i < n; i++)
                {
                    rowBuffer[rowLength++] = buffer[i];
                    if (rowLength == GridSymbols) FlushRow();
                }

                seq += n;
            }

            FlushRow();   // ligne coupée à chaque marquage (comme la grille de l'appli)
            if (mi >= ctx.MarkerEnd) break;
            MarkerRow(mi);
            var partner = ctx.PausePartner(mi);
            mi = partner > 0 && partner < ctx.MarkerEnd ? partner + 1 : mi + 1;
        }

        if (ctx.SeqEnd <= ctx.SeqStart && ctx.MarkersInPeriod == 0)
        {
            sheet.BeginRow().SkipCells(1).String(Lang.T("(aucun ping sur la période)",
                "(no ping over the period)"), XlsxStyle.Muted);
            counter.Add();
        }
    }

    // ------------------------------------------------------------------ Aides

    private static void Section(XlsxSheet sheet, string title, RowCounter counter, string? note = null)
    {
        sheet.BeginRow(18).String(title, XlsxStyle.Bold);
        if (note is not null) sheet.String(note, XlsxStyle.Muted);
        counter.Add();
    }

    private static void Text(XlsxSheet sheet, string label, string? value, RowCounter counter)
    {
        sheet.BeginRow().String(label).String(string.IsNullOrEmpty(value) ? ReportFormat.None : value);
        counter.Add();
    }

    /// <summary>Valeur numérique dans la cellule fusionnée B:K ; <paramref name="after"/> en M (texte gris).</summary>
    private static void Value(XlsxSheet sheet, string label, Action<XlsxSheet> write, RowCounter counter, string? after = null)
    {
        sheet.BeginRow().String(label);
        write(sheet);
        var used = sheet.Column;
        for (var c = used + 1; c <= ValueLastColumn; c++) sheet.SkipCells(1);
        sheet.Merge(sheet.Row, ValueFirstColumn, sheet.Row, ValueLastColumn);
        if (after is not null) sheet.SkipCells(1).String(after, XlsxStyle.Muted);
        counter.Add();
    }

    private static void DateValue(XlsxSheet sheet, string label, DateTime value, RowCounter counter) =>
        Value(sheet, label, s => s.Date(value, XlsxStyle.DateTime), counter);

    /// <summary>« automatique (route) » ou « imposée (Ethernet, 192.168.1.50) » (lot 31).</summary>
    internal static string CardText(SessionInfo info)
    {
        if (info.SourceInterface is not { } card) return Lang.T("automatique (route)", "automatic (route)");
        var address = info.Route?.SourceAddress ?? card.AddressFor(info.TargetAddress.AddressFamily);
        var name = string.IsNullOrWhiteSpace(card.Name) ? card.Description : card.Name;
        return address is null ? Lang.T($"imposée ({name})", $"forced ({name})") : Lang.T($"imposée ({name}, {address})", $"forced ({name}, {address})");
    }

    private static string IntervalText(ReportContext ctx)
    {
        if (ctx.Source.Options is not { } o) return $"{ctx.IntervalMs} ms";
        return $"{o.Probe.IntervalMs} ms, timeout {o.Probe.TimeoutMs} ms" + o.Family switch
        {
            AddressFamilyPreference.IPv4Only => Lang.T(", IPv4 forcé", ", IPv4 forced"),
            AddressFamilyPreference.IPv6Only => Lang.T(", IPv6 forcé", ", IPv6 forced"),
            _ => "",
        } + (o.Path.Enabled ? "" : Lang.T(", chemin réseau désactivé", ", network path disabled"));
    }

    internal static string StateText(SessionState state) => state switch
    {
        SessionState.Running => Lang.T("En cours (rapport exporté pendant le test)", "Running (report exported during the test)"),
        SessionState.Paused => Lang.T("En pause (rapport exporté pendant le test)", "Paused (report exported during the test)"),
        SessionState.Starting => Lang.T("Démarrage", "Starting"),
        SessionState.Idle => Lang.T("Non démarré", "Not started"),
        _ => Lang.T("Terminé", "Finished"),
    };

    private static XlsxStyle StabilityStyle(StabilityState state) => state switch
    {
        StabilityState.Stable => XlsxStyle.GoodText,
        StabilityState.MinorInstability => XlsxStyle.MediumText,
        StabilityState.MajorInstability => XlsxStyle.BadText,
        StabilityState.Outage => XlsxStyle.LostText,
        _ => XlsxStyle.Muted,
    };

    /// <summary>« +0 s », « +2 s », « +0,5 s » : début de chaque groupe de 10 (comme la règle de la grille).</summary>
    internal static string RulerLabel(int group, int intervalMs)
    {
        var ms = group * GridGroup * intervalMs;
        return ms % 1000 == 0
            ? $"+{ms / 1000} s"
            : "+" + (ms / 1000.0).ToString("0.#", ReportFormat.Culture) + " s";
    }
}
