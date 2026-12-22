using PacketWatch.Core.Classification;
using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;
using PacketWatch.Core.Statistics;

namespace PacketWatch.Core.Export;

/// <summary>
/// Onglet « Tous les points » : par bloc de <see cref="GridSymbols"/> pings, une ligne pour la box, l'opérateur, Internet et la
/// destination. Même colonne = même instant : la première ligne rouge dit où commence une coupure.
/// </summary>
public sealed partial class XlsxReportExporter
{
    private static XlsxSheetOptions PointsOptions()
    {
        var cols = new List<XlsxColumn> { new(1, 24) };
        for (var g = 0; g < GridSymbols / GridGroup; g++)
        {
            var first = GridColumn(g * GridGroup);
            cols.Add(new XlsxColumn(first, first + GridGroup - 1, 2.7));
            if (g < GridSymbols / GridGroup - 1) cols.Add(new XlsxColumn(first + GridGroup, 0.9));
        }

        return new XlsxSheetOptions { Columns = cols, ShowGridLines = false, TabColor = XlsxColors.Medium };
    }

    /// <summary>Lignes de l'onglet : une d'heure, une par point et une pour la destination dans chaque bloc.</summary>
    private static long PointsSheetRows(ReportContext ctx) =>
        ctx.Source.Points.Count == 0 ? 0 : 6 + ctx.Source.Points.Count + ctx.GridRowCount() * (ctx.Source.Points.Count + 2);

    private void WritePoints(XlsxWriter w, ReportContext ctx, RowCounter counter)
    {
        var src = ctx.Source;
        var sheet = w.AddSheet(ExportNames.PointsSheet, PointsOptions());
        sheet.BeginRow(22).String(ExportNames.PointsSheet, XlsxStyle.Title);
        sheet.BeginRow().String(Lang.T("Une même colonne montre le même instant sur toutes les lignes : la première ligne rouge en partant du haut dit où commence la coupure.",
            "A single column shows the same moment on every row: the first red row from the top shows where the outage starts."), XlsxStyle.Muted);
        sheet.BeginRow().String(Lang.T("Couleurs : comme la grille du récap · point gris : cet équipement ne répond pas au ping · case vide : pas encore interrogé.",
            "Colors: same as the summary grid · gray dot: this device does not answer pings · empty cell: not pinged yet."), XlsxStyle.Muted);
        counter.Add(3);

        foreach (var point in src.Points) Text(sheet, PointText.Name(point.Role), point.Address.ToString(), counter);
        Text(sheet, PointText.Destination, src.Info.TargetAddress.ToString(), counter);
        sheet.SkipRows(1);
        counter.Add();
        Ruler(sheet, ctx, Lang.T("Début du bloc", "Block start"), counter);

        var row = new ProbeResult[GridSymbols];
        foreach (var line in ctx.GridLines())
        {
            if (line.Marker >= 0)
            {
                MarkerRow(sheet, ctx, line.Marker, counter);
                continue;
            }

            sheet.BeginRow().Date(ctx.Local(src.Results[line.First].OffsetMs), XlsxStyle.Time);
            counter.Add();
            foreach (var point in src.Points)
            {
                Line(PointText.Name(point.Role), point.Results, line, r => point.Classify(r, _classifier));
            }

            Line(PointText.Destination, src.Results, line, r => _classifier.Classify(r, src.Info.Profile));
        }

        void Line(string name, IResultStore results, GridLine line, Func<ProbeResult, SignalLevel> classify)
        {
            sheet.BeginRow().String(name);
            Cells(sheet, row.AsSpan(0, results.CopyTo(line.First, row.AsSpan(0, line.Count))), classify);
            counter.Add();
        }
    }
}
