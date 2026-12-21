using PacketWatch.Core.Export.Xlsx;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

public sealed partial class XlsxReportExporter
{
    private static XlsxSheetOptions DataOptions() => new()
    {
        Columns =
        [
            new(1, 24), new(2, 12), new(3, 10), new(4, 6), new(5, 30), new(6, 30), new(7, 10), new(8, 19),
            new(9, 8), new(10, 10), new(11, 10), new(12, 70), new(13, 10),
        ],
        FreezeRows = 1,
        AutoFilter = new XlsxAutoFilter(1, 1, DataRowBuilder.Columns.Length),
        TabColor = XlsxColors.Gap,
    };

    /// <summary>Onglet « Données » : mêmes lignes, même ordre et mêmes colonnes que le CSV ; horodatage au format date ms.</summary>
    private void WriteData(XlsxWriter w, ReportContext ctx, RowCounter counter)
    {
        var sheet = w.AddSheet(DataSheet, DataOptions());
        sheet.BeginRow();
        foreach (var h in DataRowBuilder.Columns) sheet.String(h, XlsxStyle.Header);
        counter.Add();

        var sink = new XlsxDataSink(sheet, _csv.RowBuilder(ctx.Source), counter);
        var merger = _csv.OpenRows(ctx.Source, ctx.Options);
        while (merger.Next(sink))
        {
        }
    }

    private sealed class XlsxDataSink(XlsxSheet sheet, DataRowBuilder rows, RowCounter counter) : IDataRowSink
    {
        public void Ping(in ProbeResult r) => Write(rows.Ping(r));

        public void Hop(int hop, in HopSample s) => Write(rows.Hop(hop, s));

        public void Event(SessionMarker m) => Write(rows.Event(m));

        private void Write(in DataRow row)
        {
            sheet.BeginRow()
                 .Date(rows.Time(row.OffsetMs).DateTime, XlsxStyle.DateTimeMs)
                 .Number(row.OffsetMs)
                 .String(row.Type)
                 .Number(row.Hop)
                 .String(row.Ip)
                 .String(row.Name)
                 .Number(row.Sequence)
                 .String(row.Status)
                 .Number(row.RttMs)
                 .String(row.Category)
                 .String(row.Profile)
                 .String(row.Event)
                 .String(row.Origin);
            counter.Add();
        }
    }
}
