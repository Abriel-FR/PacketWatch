using System.Globalization;
using System.Text;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxMultiReportExporter
{
    private const int ValueLastColumn = 4;

    // ------------------------------------------------------------------ Récap

    private static XlsxSheetOptions RecapOptions() => new()
    {
        Columns =
        [
            new(1, 24), new(2, 22), new(3, 16), new(4, 11), new(5, 12), new(6, 12), new(7, 11), new(8, 11), new(9, 11),
            new(10, 14), new(11, 14), new(12, 12),
        ],
        ShowGridLines = false,
        TabColor = XlsxColors.Good,
    };

    private void WriteRecap(XlsxWriter w, MultiContext ctx, XlsxReportExporter.RowCounter counter)
    {
        var sheet = w.AddSheet(RecapSheet, RecapOptions());
        var src = ctx.Source;
        var info = src.Info;
        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _zone);

        sheet.BeginRow(22).String(Lang.T("PacketWatch — Rapport de diagnostic multi-cibles",
            "PacketWatch — Multi-target diagnostic report"), XlsxStyle.Title);
        sheet.BeginRow().String(Lang.T($"Exporté le {now.ToString("dd/MM/yyyy HH:mm:ss", ReportFormat.Culture)} · PacketWatch {_version}",
            $"Exported on {now.ToString(ReportFormat.DatePattern + " HH:mm:ss", ReportFormat.Culture)} · PacketWatch {_version}")
                                + (ctx.Machine.Length > 0 ? Lang.T($" · poste {ctx.Machine}",
                                    $" · computer {ctx.Machine}") : ""), XlsxStyle.Muted);
        sheet.SkipRows(1);
        counter.Add(3);

        // ── Diagnostic ──
        Section(sheet, "Diagnostic", counter);
        Text(sheet, "Destination", info.Destination, counter);
        Text(sheet, Lang.T("IP cible", "Target IP"), info.TargetAddress.ToString(), counter);
        if (info.Route is { } route)
        {
            Text(sheet, Lang.T("IP source", "Source IP"), route.SourceAddress.ToString(), counter);
            Text(sheet, "Interface", ReportFormat.InterfaceLabel(route), counter);
        }
        else
        {
            Text(sheet, Lang.T("IP source", "Source IP"), Lang.T("Réseau indisponible", "Network unavailable"), counter);
            Text(sheet, "Interface", ReportFormat.None, counter);
        }

        Text(sheet, Lang.T("Carte", "Network card"), XlsxReportExporter.CardText(info), counter);
        Text(sheet, Lang.T("Intervalle", "Interval"), IntervalText(ctx), counter);
        Value(sheet, Lang.T("Début", "Start"), s => s.Date(ctx.Local(0), XlsxStyle.DateTime), counter);
        Value(sheet, src.State is SessionState.Running or SessionState.Paused or SessionState.Starting ? Lang.T("Fin (instantané)", "End (snapshot)") : Lang.T("Fin", "End"),
              s => s.Date(ctx.Local(src.CapturedOffsetMs), XlsxStyle.DateTime), counter);
        Value(sheet, Lang.T("Durée",
            "Duration"), s => s.Duration(TimeSpan.FromMilliseconds(src.CapturedOffsetMs)), counter, ReportFormat.Duration(src.CapturedOffsetMs));
        Text(sheet, Lang.T("État", "Status"), XlsxReportExporter.StateText(src.State).Replace(Lang.T("rapport exporté pendant le test", "report exported during the test"), Lang.T("rapport exporté pendant le diagnostic", "report exported during the diagnostic"),
            StringComparison.Ordinal), counter);
        if (ctx.IsPartial)
        {
            Text(sheet, Lang.T("Période exportée", "Exported period"),
                 $"{ctx.Clock(ctx.PeriodStartMs)} → {ctx.Clock(ctx.PeriodEndMs)} ({ReportFormat.Duration(ctx.PeriodEndMs - ctx.PeriodStartMs)})", counter);
        }

        Value(sheet, Lang.T("Tours", "Rounds"), s => s.Number(ctx.Rounds, XlsxStyle.Integer), counter);
        Text(sheet, Lang.T("Cibles",
            "Targets"), ctx.Lanes.Count.ToString(CultureInfo.InvariantCulture) + Lang.T(" : ", ": ") + string.Join(", ", ctx.Lanes.Select(l => l.Label)), counter);
        Text(sheet, "Version", _version.Length > 0 ? $"PacketWatch {_version}" : "PacketWatch", counter);
        Text(sheet, Lang.T("Poste", "Computer"), ctx.Machine.Length > 0 ? ctx.Machine : ReportFormat.None, counter);
        sheet.SkipRows(1);
        counter.Add();

        // ── Verdict ──
        var snapshot = src.Snapshot;
        var verdict = snapshot.Verdict;
        var window = MultiReportText.WindowLabel(src.Options?.VerdictWindow ?? TimeSpan.FromSeconds(60));
        Section(sheet, "Verdict", counter, Lang.T($"à l'instant de l'export, fenêtre glissante de {window}", $"at export time, sliding window of {window}"));
        sheet.BeginRow().String("Verdict").String(MultiReportText.VerdictTitle(verdict.Zone), VerdictStyle(verdict.Zone));
        sheet.BeginRow().String(Lang.T("Détail", "Detail")).String(MultiReportText.VerdictDetail(snapshot, src.Options));
        sheet.BeginRow().String(Lang.T("Chaîne",
            "Chain")).String(MultiReportText.Chain(snapshot, info.Route?.SourceAddress.ToString()));
        sheet.BeginRow().SkipCells(1).String(Lang.T($"pertes de chaque cible sur {window} ; [cible] : premier maillon en cause",
            $"losses of each target over {window}; [target]: first faulty link"), XlsxStyle.Muted);
        counter.Add(4);
        if (verdict.SuggestHostCheck)
        {
            sheet.BeginRow().String(Lang.T("Voir Poste", "See Computer")).String(
                Lang.T("Événements du poste dans la même minute : la cause peut être ce poste (lien, Wi-Fi, carte), voir l'onglet « Poste ».",
                    "Computer events in the same minute: the cause may be this computer (link, Wi-Fi, network card), see the “Computer” sheet."),
                XlsxStyle.BadText);
            counter.Add();
        }

        if (src.Host?.Correlation is { } correlation && HostText.ProbableCause(correlation) is { } cause)
        {
            sheet.BeginRow().String(Lang.T("Cause (poste)", "Cause (computer)")).String(cause, XlsxStyle.BadText);
            counter.Add();
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Couloirs ──
        Section(sheet, Lang.T("Cibles", "Targets"), counter, Lang.T("perte cumul depuis le début ; 1 min : fenêtre du verdict ; pertes simultanées : part des pertes de la destination au même tour", "total loss since the start; 1 min: verdict window; simultaneous losses: share of the destination's losses in the same round"));
        sheet.BeginRow();
        foreach (var h in LaneTableColumns) sheet.String(h, XlsxStyle.Header);
        counter.Add();
        var options = src.Options ?? new MultiTargetOptions(info.Destination);
        foreach (var lane in ctx.Lanes)
        {
            var l = lane.Snapshot;
            var st = l.Statistics;
            var isDst = l.Lane.Role == LaneRole.Destination;
            sheet.BeginRow().String(l.Lane.Label).String(lane.Ip ?? Lang.T("non résolue",
                "unresolved"), lane.Ip is null ? XlsxStyle.Muted : XlsxStyle.Default)
                 .Number(l.FirstRound, XlsxStyle.Integer).Number(st.Sent, XlsxStyle.Integer);
            Percent(sheet, st.Completed == 0 ? null : st.LossPercent, st.LossPercent >= options.LaneLossPercent);
            Percent(sheet, l.Address is null ? null : l.WindowLossPercent, l.WindowLossPercent >= options.LaneLossPercent);
            sheet.Number(st.AvgRttMs, XlsxStyle.Decimal1).Number(st.MaxRttMs, XlsxStyle.Integer).Number(st.JitterMs, XlsxStyle.Decimal1);
            Percent(sheet, isDst ? null : l.SimultaneousPercent, l.SimultaneousPercent >= options.SimultaneousPercent);
            Percent(sheet, isDst ? null : l.SimultaneousPercentTotal, false);
            sheet.String(LaneNote(ctx, lane), XlsxStyle.Muted);
            counter.Add();
        }

        sheet.SkipRows(1);
        counter.Add();

        // ── Événements ──
        var events = ctx.Events();
        Section(sheet, Lang.T("Événements", "Events"), counter, Lang.T("pauses, coupures de la destination, réseau, poste", "pauses, destination outages, network, computer"));
        sheet.BeginRow().String(Lang.T("Heure", "Time"), XlsxStyle.Header).String(Lang.T("Origine", "Source"), XlsxStyle.Header).String(Lang.T("Événement", "Event"), XlsxStyle.Header);
        for (var c = 4; c <= LaneTableColumns.Length; c++) sheet.Blank(XlsxStyle.Header);
        sheet.Merge(sheet.Row, 3, sheet.Row, LaneTableColumns.Length);
        counter.Add();
        if (events.Count == 0)
        {
            sheet.BeginRow().SkipCells(2).String(Lang.T("Aucun événement sur la période.",
                "No event over the period."), XlsxStyle.Muted);
            counter.Add();
        }

        for (var i = 0; i < events.Count && i < XlsxReportExporter.MaxListedEvents; i++)
        {
            var e = events[i];
            sheet.BeginRow().Date(ctx.Local(e.OffsetMs), XlsxStyle.Time).String(ExportNames.Origin(e.Origin)).String(e.Label);
            counter.Add();
        }

        if (events.Count > XlsxReportExporter.MaxListedEvents)
        {
            sheet.BeginRow().SkipCells(2)
                 .String(Lang.T($"… et {events.Count - XlsxReportExporter.MaxListedEvents} autres événements (détail dans l'onglet « Données »).",
                     $"… and {events.Count - XlsxReportExporter.MaxListedEvents} more events (details in the “Data” sheet)."),
                     XlsxStyle.Muted);
            counter.Add();
        }
    }

    /// <summary>« ajoutée au tour 120 », « non résolue », « destination ».</summary>
    private static string LaneNote(MultiContext ctx, LaneView lane)
    {
        if (lane.Snapshot.Address is null) return Lang.T("non sondée", "not pinged");
        if (lane.Lane.Role == LaneRole.Destination) return "destination";
        if (lane.Snapshot.FirstRound > 0) return Lang.T($"ajoutée au tour {lane.Snapshot.FirstRound}",
            $"added at round {lane.Snapshot.FirstRound}");
        return lane.Lane.MergedWithDns ? Lang.T("passerelle et DNS", "gateway and DNS") : "";
    }

    private static void Percent(XlsxSheet sheet, double? percent, bool warn)
    {
        if (percent is not { } p)
        {
            sheet.String(ReportFormat.None, XlsxStyle.Muted);
            return;
        }

        if (warn) sheet.String(ReportFormat.Percent(p), XlsxStyle.BadText);
        else sheet.Number(p / 100, XlsxStyle.Percent2);
    }

    private static XlsxStyle VerdictStyle(LocalizationZone zone) => zone switch
    {
        LocalizationZone.Pending => XlsxStyle.Muted,
        LocalizationZone.None => XlsxStyle.GoodText,
        _ => XlsxStyle.BadText,
    };

    private static string IntervalText(MultiContext ctx)
    {
        if (ctx.Source.Options is not { } o) return $"{ctx.IntervalMs} ms";
        return $"{o.Probe.IntervalMs} ms, timeout {o.Probe.TimeoutMs} ms" + o.Family switch
        {
            AddressFamilyPreference.IPv4Only => Lang.T(", IPv4 forcé", ", IPv4 forced"),
            AddressFamilyPreference.IPv6Only => Lang.T(", IPv6 forcé", ", IPv6 forced"),
            _ => "",
        } + (o.Host.Enabled ? "" : Lang.T(", relevé du poste désactivé", ", computer monitoring disabled"));
    }

    // ------------------------------------------------------------------ Couloirs

    private static XlsxSheetOptions LanesOptions()
    {
        var cols = new List<XlsxColumn> { new(1, 24) };
        const int groups = XlsxReportExporter.GridSymbols / XlsxReportExporter.GridGroup;
        for (var g = 0; g < groups; g++)
        {
            var first = XlsxReportExporter.GridColumn(g * XlsxReportExporter.GridGroup);
            cols.Add(new XlsxColumn(first, first + XlsxReportExporter.GridGroup - 1, 2.7));
            if (g < groups - 1) cols.Add(new XlsxColumn(first + XlsxReportExporter.GridGroup, 0.9));
        }

        return new XlsxSheetOptions { Columns = cols, ShowGridLines = false, TabColor = XlsxColors.Medium };
    }

    /// <summary>
    /// Onglet « Couloirs » : blocs de 60 tours alignés sur le tour commun (une ligne d'en-tête avec l'heure du premier tour, puis une
    /// ligne par cible aux mêmes colonnes), cases colorées du lot 20, tours absents vides, marquages communs sur une ligne.
    /// </summary>
    private void WriteLanes(XlsxWriter w, MultiContext ctx, XlsxReportExporter.RowCounter counter)
    {
        var sheet = w.AddSheet(LanesSheet, LanesOptions());
        var last = XlsxReportExporter.GridLastColumn;
        sheet.BeginRow(22).String(Lang.T("Couloirs", "Lanes"), XlsxStyle.Title);
        sheet.BeginRow().String(Lang.T($"1 case = 1 tour ({ctx.IntervalMs} ms), 1 bloc = {BlockRounds} tours ",
            $"1 cell = 1 round ({ctx.IntervalMs} ms), 1 block = {BlockRounds} rounds ")
                                + Lang.T($"({ReportFormat.Duration(BlockRounds * ctx.IntervalMs)}), même tour = même colonne pour toutes les cibles",
                                    $"({ReportFormat.Duration(BlockRounds * ctx.IntervalMs)}), same round = same column for all targets"),
                                XlsxStyle.Muted);
        counter.Add(2);

        // Légende (profil de chaque cible : LAN ou Internet selon son adresse).
        (XlsxStyle Style, string Symbol, string Text)[] legend =
        [
            (XlsxStyle.Good, SignalSymbols.Bar.ToString(), Lang.T("bon", "good")),
            (XlsxStyle.Medium, SignalSymbols.Bar.ToString(), Lang.T("moyen", "fair")),
            (XlsxStyle.Bad, SignalSymbols.Bar.ToString(), Lang.T("mauvais", "poor")),
            (XlsxStyle.Lost, SignalSymbols.Bar.ToString(), Lang.T("perdu", "lost")),
            (XlsxStyle.GapLabel, "", Lang.T("pause / réseau", "pause / network")),
            (XlsxStyle.HostLabel, "", Lang.T("événement du poste", "computer event")),
        ];
        sheet.BeginRow().String(Lang.T("Légende", "Legend"), XlsxStyle.Muted);
        var col = 2;
        for (var i = 0; i < legend.Length; i++)
        {
            var (style, symbol, text) = legend[i];
            var target = XlsxReportExporter.GridColumn(i * XlsxReportExporter.GridGroup);
            sheet.SkipCells(target - col);
            if (symbol.Length == 0) sheet.Blank(style);
            else sheet.String(symbol, style);
            sheet.String(text, XlsxStyle.Muted);
            col = target + 2;
        }

        sheet.BeginRow().SkipCells(1).String(Lang.T("case vide : tour absent (cible ajoutée plus tard, non résolue, ou réponse en attente) ; ",
            "empty cell: no round (target added later, unresolved, or reply pending); ")
                                             + Lang.T("seuils : profil LAN ou Internet de chaque cible",
                                                 "thresholds: LAN or Internet profile of each target"), XlsxStyle.Muted);
        counter.Add(2);

        sheet.BeginRow().String(Lang.T("Début du bloc", "Block start"), XlsxStyle.Header);
        col = 2;
        for (var g = 0; g < XlsxReportExporter.GridSymbols / XlsxReportExporter.GridGroup; g++)
        {
            var target = XlsxReportExporter.GridColumn(g * XlsxReportExporter.GridGroup);
            sheet.SkipCells(target - col);
            sheet.String(XlsxReportExporter.RulerLabel(g, ctx.IntervalMs), XlsxStyle.Muted);
            col = target + 1;
        }

        counter.Add();

        var cells = new ProbeResult?[BlockRounds];
        var any = false;
        foreach (var item in ctx.Layout())
        {
            any = true;
            if (item.MarkerIndex >= 0)
            {
                var m = ctx.Source.Markers[item.MarkerIndex];
                var style = m.Kind == MarkerKind.HostEvent ? XlsxStyle.HostLabel : XlsxStyle.GapLabel;
                sheet.BeginRow().Date(ctx.Local(m.OffsetMs), XlsxStyle.Time).String(ctx.MarkerText(item.MarkerIndex), style);
                for (var c = 3; c <= last; c++) sheet.Blank(style);
                sheet.Merge(sheet.Row, 2, sheet.Row, last);
                counter.Add();
                continue;
            }

            var n = item.End - item.First;
            sheet.BeginRow().Date(ctx.Local(ctx.RoundOffset(item.First)), XlsxStyle.Time)
                 .String(n == 1 ? Lang.T($"tour {item.First}", $"round {item.First}") : Lang.T($"tours {item.First} à {item.End - 1}", $"rounds {item.First} to {item.End - 1}"), XlsxStyle.Muted);
            counter.Add();
            foreach (var lane in ctx.Lanes)
            {
                sheet.BeginRow().String(lane.Ip is null ? Lang.T($"{lane.Label} (non résolue)",
                    $"{lane.Label} (unresolved)") : lane.Label);
                ctx.ReadLane(lane, item.First, item.End, cells.AsSpan(0, n));
                var pending = 0;
                for (var k = 0; k < n; k++)
                {
                    if (k > 0 && k % XlsxReportExporter.GridGroup == 0) pending++;
                    if (cells[k] is not { } r)
                    {
                        pending++;
                        continue;
                    }

                    var level = ctx.Classifier.Classify(r, lane.Profile);
                    if (level == SignalLevel.Pending)
                    {
                        pending++;
                        continue;
                    }

                    if (pending > 0) sheet.SkipCells(pending);
                    pending = 0;
                    sheet.String(SignalSymbols.ToChar(level).ToString(), XlsxStyles.ForLevel(level));
                }

                counter.Add();
            }
        }

        if (!any)
        {
            sheet.BeginRow().SkipCells(1).String(Lang.T("(aucun tour sur la période)",
                "(no round over the period)"), XlsxStyle.Muted);
            counter.Add();
        }
    }

    // ------------------------------------------------------------------ Données

    private static XlsxSheetOptions DataOptions() => new()
    {
        Columns =
        [
            new(1, 24), new(2, 12), new(3, 10), new(4, 8), new(5, 22), new(6, 28), new(7, 8), new(8, 10), new(9, 19), new(10, 60),
            new(11, 10),
        ],
        FreezeRows = 1,
        AutoFilter = new XlsxAutoFilter(1, 1, DataColumns.Count),
        TabColor = XlsxColors.Gap,
    };

    private void WriteData(XlsxWriter w, MultiContext ctx, XlsxReportExporter.RowCounter counter)
    {
        var sheet = w.AddSheet(DataSheet, DataOptions());
        sheet.BeginRow();
        foreach (var h in DataColumns) sheet.String(h, XlsxStyle.Header);
        counter.Add();
        foreach (var row in ctx.DataRows())
        {
            sheet.BeginRow()
                 .Date(ctx.Local(row.OffsetMs), XlsxStyle.DateTimeMs)
                 .Number(row.OffsetMs)
                 .String(row.Type)
                 .Number(row.Round)
                 .String(row.Target)
                 .String(row.Ip)
                 .Number(row.RttMs)
                 .String(row.Category)
                 .String(row.Status)
                 .String(row.Event)
                 .String(row.Origin);
            counter.Add();
        }
    }

    // ------------------------------------------------------------------ CSV

    /// <summary>
    /// CSV multi-cibles : lignes des « Données », séparateur et horodatage selon <see cref="ExportOptions.Format"/> (français : « ; »,
    /// BOM, <c>jj/mm/aaaa hh:mm:ss,mmm</c>), découpage en fichiers numérotés au-delà de la limite d'Excel si
    /// <see cref="ExportOptions.SplitFiles"/> (lot 15).
    /// </summary>
    private ExportResult ExportCsv(MultiContext ctx, string path, IProgress<ExportProgress>? progress, CancellationToken ct)
    {
        var temps = new List<(string Temp, string Final)>();
        long written = 0;
        try
        {
            var total = ctx.DataRowCount();
            if (total == 0) return new ExportResult(ExportError.NothingToExport, [], 0, Lang.T("Aucune ligne dans la période choisie.",
                "No row in the chosen period."));
            var fr = ctx.Options.Format == CsvFormat.FrenchExcel;
            var sep = fr ? ';' : ',';
            var split = ctx.Options.SplitFiles && total > _maxRowsPerFile;
            var fullPath = Path.GetFullPath(path);
            var encoding = new UTF8Encoding(fr);
            var header = string.Join(sep, DataColumns);
            var sb = new StringBuilder(256);
            using var rows = ctx.DataRows().GetEnumerator();
            var more = rows.MoveNext();
            var fileNumber = 0;
            while (more)
            {
                fileNumber++;
                var final = split ? CsvExporter.NumberedPath(fullPath, fileNumber) : fullPath;
                var temp = Path.Combine(Path.GetDirectoryName(final) ?? "", $"~{Path.GetFileName(final)}.{Guid.NewGuid():N}.tmp");
                temps.Add((temp, final));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                using (var writer = new StreamWriter(stream, encoding, 1 << 16) { NewLine = "\r\n" })
                {
                    writer.WriteLine(header);
                    var inFile = 0;
                    while (more && (!split || inFile < _maxRowsPerFile))
                    {
                        sb.Clear();
                        FormatCsv(sb, ctx, rows.Current, fr, sep);
                        writer.Write(sb);
                        writer.WriteLine();
                        inFile++;
                        written++;
                        if ((written & (Block - 1)) == 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            progress?.Report(new ExportProgress(written, total));
                        }

                        more = rows.MoveNext();
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            var files = new List<string>(temps.Count);
            foreach (var (temp, final) in temps)
            {
                File.Move(temp, final, overwrite: true);
                files.Add(final);
            }

            temps.Clear();
            progress?.Report(new ExportProgress(written, written));
            return new ExportResult(ExportError.None, files, written);
        }
        finally
        {
            foreach (var (temp, _) in temps)
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning("PacketWatch export : temporaire non supprimé {0} : {1}", temp, ex.Message);
                }
            }
        }
    }

    private static void FormatCsv(StringBuilder sb, MultiContext ctx, in MultiDataRow row, bool fr, char sep)
    {
        var inv = CultureInfo.InvariantCulture;
        var t = ctx.At(row.OffsetMs);
        sb.Append(fr ? t.ToString("dd/MM/yyyy HH:mm:ss,fff", inv) : t.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", inv)).Append(sep);
        sb.Append(row.OffsetMs.ToString(inv)).Append(sep);
        Field(row.Type);
        sb.Append(row.Round.ToString(inv)).Append(sep);
        Field(row.Target);
        Field(row.Ip);
        if (row.RttMs is { } rtt) sb.Append(rtt.ToString(inv));
        sb.Append(sep);
        Field(row.Category);
        Field(row.Status);
        Field(row.Event);
        CsvRowFormatter.Escape(sb, row.Origin, sep);

        void Field(string? value)
        {
            CsvRowFormatter.Escape(sb, value, sep);
            sb.Append(sep);
        }
    }

    // ------------------------------------------------------------------ Aides

    private static void Section(XlsxSheet sheet, string title, XlsxReportExporter.RowCounter counter, string? note = null)
    {
        sheet.BeginRow(18).String(title, XlsxStyle.Bold);
        if (note is not null) sheet.String(note, XlsxStyle.Muted);
        counter.Add();
    }

    private static void Text(XlsxSheet sheet, string label, string? value, XlsxReportExporter.RowCounter counter)
    {
        sheet.BeginRow().String(label).String(string.IsNullOrEmpty(value) ? ReportFormat.None : value);
        counter.Add();
    }

    /// <summary>Valeur dans la cellule fusionnée B:D ; <paramref name="after"/> en E (texte gris).</summary>
    private static void Value(XlsxSheet sheet, string label, Action<XlsxSheet> write, XlsxReportExporter.RowCounter counter, string? after = null)
    {
        sheet.BeginRow().String(label);
        write(sheet);
        for (var c = sheet.Column + 1; c <= ValueLastColumn; c++) sheet.SkipCells(1);
        sheet.Merge(sheet.Row, 2, sheet.Row, ValueLastColumn);
        if (after is not null) sheet.SkipCells(1).String(after, XlsxStyle.Muted);
        counter.Add();
    }
}
