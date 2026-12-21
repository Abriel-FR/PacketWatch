using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Host;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    /// <summary>Noms des onglets, dans l'ordre du classeur.</summary>
    public const string RecapSheet = "Récap";
    public const string PathSheet = "Chemin réseau";
    public const string NearbySheet = "Réseaux à proximité";
    public const string DataSheet = "Données";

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

        sheet.BeginRow(22).String("PacketWatch — Rapport de test", XlsxStyle.Title);
        sheet.BeginRow().String($"Exporté le {now.ToString("dd/MM/yyyy HH:mm:ss", ReportFormat.Culture)} · PacketWatch {_version}"
                                + (ctx.Machine.Length > 0 ? $" · poste {ctx.Machine}" : ""), XlsxStyle.Muted);
        sheet.SkipRows(1);
        counter.Add(3);

        // ── Test ──
        Section(sheet, "Test", counter);
        Text(sheet, "Destination", info.Destination, counter);
        Text(sheet, "IP cible", info.TargetAddress.ToString(), counter);
        if (info.Route is { } route)
        {
            Text(sheet, "IP source", route.SourceAddress.ToString(), counter);
            var desc = string.IsNullOrWhiteSpace(route.InterfaceDescription)
                       || string.Equals(route.InterfaceDescription, route.InterfaceName, StringComparison.OrdinalIgnoreCase)
                ? "" : $" — {route.InterfaceDescription}";
            Text(sheet, "Interface", ReportFormat.InterfaceLabel(route) + desc, counter);
        }
        else
        {
            Text(sheet, "IP source", "Réseau indisponible", counter);
            Text(sheet, "Interface", ReportFormat.None, counter);
        }

        Text(sheet, "Carte", CardText(info), counter);

        var profile = ctx.Profile;
        Text(sheet, "Profil", $"{profile.DisplayName} (bon < {profile.MediumFromMs} ms, mauvais ≥ {profile.BadFromMs} ms)", counter);
        Text(sheet, "Intervalle", IntervalText(ctx), counter);
        DateValue(sheet, "Début", ctx.Local(0), counter);
        DateValue(sheet, src.State is SessionState.Running or SessionState.Paused or SessionState.Starting ? "Fin (instantané)" : "Fin",
                  ctx.Local(src.CapturedOffsetMs), counter);
        Value(sheet, "Durée", s => s.Duration(TimeSpan.FromMilliseconds(src.CapturedOffsetMs)), counter,
              ReportFormat.Duration(src.CapturedOffsetMs));
        Text(sheet, "État", StateText(src.State), counter);
        if (ctx.IsPartial)
        {
            Text(sheet, "Période exportée",
                 $"{ctx.Clock(ctx.PeriodStartMs)} → {ctx.Clock(ctx.PeriodEndMs)} ({ReportFormat.Duration(ctx.PeriodEndMs - ctx.PeriodStartMs)})",
                 counter);
        }

        Text(sheet, "Version", _version.Length > 0 ? $"PacketWatch {_version}" : "PacketWatch", counter);
        Text(sheet, "Poste", ctx.Machine.Length > 0 ? ctx.Machine : ReportFormat.None, counter);
        sheet.SkipRows(1);
        counter.Add();

        // ── Mesures ──
        var st = ctx.Stats();
        Section(sheet, "Mesures", counter, ctx.IsPartial ? "sur la période exportée" : null);
        Value(sheet, "Paquets envoyés", s => s.Number(st.Sent, XlsxStyle.Integer), counter);
        Value(sheet, "Réponses", s => s.Number(st.Received, XlsxStyle.Integer), counter);
        Value(sheet, "Perdus", s => s.Number(st.Lost, XlsxStyle.Integer), counter);
        Value(sheet, "Taux de perte", s => s.Number(st.LossPercent / 100, XlsxStyle.Percent2), counter);
        Value(sheet, "Latence min (ms)", s => s.Number(st.Min, XlsxStyle.Integer), counter, st.Min is null ? ReportFormat.None : null);
        Value(sheet, "Latence moyenne (ms)", s => s.Number(st.Avg, XlsxStyle.Decimal1), counter, st.Avg is null ? ReportFormat.None : null);
        Value(sheet, "Latence max (ms)", s => s.Number(st.Max, XlsxStyle.Integer), counter, st.Max is null ? ReportFormat.None : null);
        Value(sheet, "Gigue (ms)", s => s.Number(st.Jitter, XlsxStyle.Decimal1), counter, st.Jitter is null ? ReportFormat.None : null);
        Value(sheet, "Pire série de pertes", s => s.Number(st.WorstStreak, XlsxStyle.Integer), counter,
              st.WorstStreakOffsetMs is { } wo ? $"à {ctx.Clock(wo)}" : null);
        sheet.SkipRows(1);
        counter.Add();

        // ── Indicateur ──
        Section(sheet, "Indicateur de stabilité", counter, "à l'instant de l'export, fenêtre glissante");
        var window = StabilityExplanation.Analyze(src.Results, src.PingCount, profile, _classifier, _thresholds);
        var correlation = src.Host?.Correlation;
        var detail = StabilityExplanation.Detail(src.Stability, window, profile, _thresholds, ctx.IntervalMs, correlation);
        sheet.BeginRow().String("État").String(ReportFormat.StabilityLabel(src.Stability), StabilityStyle(src.Stability));
        counter.Add();
        if (detail.Length > 0)
        {
            sheet.BeginRow().String("Explication").String(detail);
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
            if (i == 0) row.String("Cause (poste)").String(cause[i], XlsxStyle.BadText);
            else row.SkipCells(1).String(cause[i]);
            counter.Add();
        }

        sheet.BeginRow().String("Règles", XlsxStyle.Muted);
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
        Section(sheet, "Événements", counter, "pauses, coupures, réseau, changements de chemin, poste");
        sheet.BeginRow().String("Heure", XlsxStyle.Header).String("Événement", XlsxStyle.Header);
        for (var c = 3; c <= GridLastColumn; c++) sheet.Blank(XlsxStyle.Header);
        sheet.Merge(sheet.Row, 2, sheet.Row, GridLastColumn);
        sheet.String("Origine", XlsxStyle.Header);
        counter.Add();
        if (events.Count == 0)
        {
            sheet.BeginRow().SkipCells(1).String("Aucun événement sur la période.", XlsxStyle.Muted);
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
                 .String($"… et {events.Count - MaxListedEvents} autres événements (détail dans l'onglet « Données »).", XlsxStyle.Muted);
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
        Section(sheet, "Grille", counter,
            $"1 case = 1 ping, 1 ligne = {ReportFormat.Duration(GridSymbols * ctx.IntervalMs)}, heure de début de ligne en colonne A");

        // Légende : une entrée au début de chaque groupe.
        var profile = ctx.Profile;
        (XlsxStyle Style, string Symbol, string Text)[] legend =
        [
            (XlsxStyle.Good, SignalSymbols.Bar.ToString(), $"bon < {profile.MediumFromMs} ms"),
            (XlsxStyle.Medium, SignalSymbols.Bar.ToString(), $"moyen < {profile.BadFromMs} ms"),
            (XlsxStyle.Bad, SignalSymbols.Bar.ToString(), $"mauvais ≥ {profile.BadFromMs} ms"),
            (XlsxStyle.Lost, SignalSymbols.Bar.ToString(), "perdu"),
            (XlsxStyle.GapLabel, "", "pause / événement"),
            (XlsxStyle.Default, "", "case vide : en attente"),
        ];
        sheet.BeginRow().String("Légende", XlsxStyle.Muted);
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
            sheet.BeginRow().SkipCells(GridColumn(0) - 1).Blank(XlsxStyle.HostLabel).String("événement du poste", XlsxStyle.Muted);
            counter.Add();
        }

        // Règle : décalage du début de chaque groupe.
        sheet.BeginRow().String("Début de ligne", XlsxStyle.Header);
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
            sheet.BeginRow().SkipCells(1).String("(aucun ping sur la période)", XlsxStyle.Muted);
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
        if (info.SourceInterface is not { } card) return "automatique (route)";
        var address = info.Route?.SourceAddress ?? card.AddressFor(info.TargetAddress.AddressFamily);
        var name = string.IsNullOrWhiteSpace(card.Name) ? card.Description : card.Name;
        return address is null ? $"imposée ({name})" : $"imposée ({name}, {address})";
    }

    private static string IntervalText(ReportContext ctx)
    {
        if (ctx.Source.Options is not { } o) return $"{ctx.IntervalMs} ms";
        return $"{o.Probe.IntervalMs} ms, timeout {o.Probe.TimeoutMs} ms" + o.Family switch
        {
            AddressFamilyPreference.IPv4Only => ", IPv4 forcé",
            AddressFamilyPreference.IPv6Only => ", IPv6 forcé",
            _ => "",
        } + (o.Path.Enabled ? "" : ", chemin réseau désactivé");
    }

    internal static string StateText(SessionState state) => state switch
    {
        SessionState.Running => "En cours (rapport exporté pendant le test)",
        SessionState.Paused => "En pause (rapport exporté pendant le test)",
        SessionState.Starting => "Démarrage",
        SessionState.Idle => "Non démarré",
        _ => "Terminé",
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
