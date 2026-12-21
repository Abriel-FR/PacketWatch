using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Multi;
using PacketWatch.Core.Session;

namespace PacketWatch.App.ViewModels;

/// <summary>Bilan de « Tout exporter… » (lot 32).</summary>
/// <param name="Saved">Fichiers enregistrés (un par onglet réussi).</param>
/// <param name="Failed">Onglets en échec (instantané impossible ou erreur d'écriture).</param>
/// <param name="Skipped">Onglets sans données dans le format choisi.</param>
/// <param name="Cancelled">Annulé par l'utilisateur (fichiers déjà écrits conservés).</param>
/// <param name="Files">Fichiers écrits, dans l'ordre des onglets.</param>
public sealed record ExportAllSummary(int Saved, int Failed, int Skipped, bool Cancelled, IReadOnlyList<string> Files);

/// <summary>
/// Lot 32 (plan V3 §A4) : « Tout exporter… » — un dossier choisi, un fichier par onglet de test ou multi-cibles ouvert ayant
/// des données, noms proposés habituels (suffixe <c>_2</c>, <c>_3</c>… si le nom existe déjà), même format pour tous (dernier
/// format choisi), réglages par défaut (Excel sans « Données », CSV en un fichier), relevé « Réseaux à proximité »
/// pris une seule fois et partagé par tous les fichiers de test ; progression globale, annulation propre, bilan, une ligne de
/// journal par fichier.
/// </summary>
public sealed partial class MainWindowViewModel
{
    internal static string ExportAllDisabledTooltip => Lang.T("Tout exporter… : aucun onglet de test ou multi-cibles démarré.",
        "Export all…: no test or multi-target tab started.");
    internal static string ExportAllTooltipText =>
        Lang.T("Un fichier par onglet de test ou multi-cibles ouvert, dans un dossier choisi (format du dernier export, réglages par défaut)",
               "One file per open test or multi-target tab, in a folder you choose (format of the last export, default settings)");

    private readonly Func<Task<string?>>? _pickFolder;
    private CancellationTokenSource? _exportAllCts;
    private readonly List<string> _exportAllLog = [];

    /// <summary>« Tout exporter… » actif : au moins un onglet démarré, dossier choisissable, pas d'export global en cours.</summary>
    [ObservableProperty] public partial bool CanExportAll { get; private set; }

    [ObservableProperty] public partial string ExportAllTooltip { get; private set; } = ExportAllDisabledTooltip;

    [ObservableProperty] public partial bool IsExportingAll { get; private set; }
    [ObservableProperty] public partial string ExportAllProgressText { get; private set; } = "";
    [ObservableProperty] public partial double ExportAllProgressValue { get; private set; }
    [ObservableProperty] public partial bool IsExportAllIndeterminate { get; private set; }

    /// <summary>Bilan du dernier « Tout exporter… » (bandeau sous les onglets) ; <c>null</c> : rien à afficher.</summary>
    [ObservableProperty] public partial string? ExportAllMessage { get; private set; }
    [ObservableProperty] public partial string? ExportAllMessageTooltip { get; private set; }

    /// <summary>Bilan avec au moins un échec (couleur du bandeau).</summary>
    [ObservableProperty] public partial bool ExportAllHasFailures { get; private set; }

    /// <summary>Lignes de journal du dernier « Tout exporter… » (mêmes textes que le journal ; tests).</summary>
    internal IReadOnlyList<string> LastExportAllLog => [.. _exportAllLog];

    /// <summary>Tests : appelé avant chaque fichier (index de 0), sur le thread de l'export.</summary>
    internal Action<int>? ExportAllFileStarting { get; set; }

    private static bool HasExportData(TabViewModel tab) => tab switch
    {
        TestTabViewModel t => t.HasExportData,
        MultiTargetTabViewModel m => m.HasExportData,
        _ => false,
    };

    private void OnExportableTabChanged(object? sender, PropertyChangedEventArgs e) => UpdateExportAllState();

    private void UpdateExportAllState()
    {
        var can = !_disposed && _pickFolder is not null && !IsExportingAll && Tabs.Any(HasExportData);
        if (CanExportAll != can)
        {
            CanExportAll = can;
            ExportAllCommand.NotifyCanExecuteChanged();
        }

        ExportAllTooltip = IsExportingAll ? Lang.T("Export de tous les onglets en cours…", "Exporting all tabs…")
            : can ? ExportAllTooltipText
            : ExportAllDisabledTooltip;
    }

    partial void OnIsExportingAllChanged(bool value) => UpdateExportAllState();

    /// <summary>« Tout exporter… » (menu « + » et barre des onglets) : dossier choisi puis un fichier par onglet.</summary>
    [RelayCommand(CanExecute = nameof(CanExportAll))]
    private async Task ExportAllAsync()
    {
        if (_pickFolder is null || IsExportingAll || _disposed) return;
        string? folder;
        try
        {
            folder = await _pickFolder();
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : choix du dossier de « Tout exporter » : {0}", ex);
            ShowExportAllMessage(Lang.T("Tout exporter : le choix du dossier a échoué.",
                "Export all: choosing the folder failed."), null, failures: true);
            return;
        }

        if (string.IsNullOrWhiteSpace(folder) || _disposed) return;   // boîte annulée
        await ExportAllToAsync(folder);
    }

    /// <summary>« Annuler » de la progression : interrompt le fichier en cours (temporaire supprimé), garde les fichiers écrits.</summary>
    [RelayCommand]
    private void CancelExportAll()
    {
        if (!IsExportingAll) return;
        CancelExportAllInternal();
        ExportAllProgressText = Lang.T("Annulation…", "Canceling…");
    }

    private void CancelExportAllInternal()
    {
        try { _exportAllCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void DismissExportAll()
    {
        ExportAllMessage = null;
        ExportAllMessageTooltip = null;
        ExportAllHasFailures = false;
    }

    private void ShowExportAllMessage(string text, string? tooltip, bool failures)
    {
        ExportAllMessage = text;
        ExportAllMessageTooltip = tooltip;
        ExportAllHasFailures = failures;
    }

    /// <summary>Un fichier par onglet exportable, dans <paramref name="folder"/>. Ne lève jamais d'exception.</summary>
    internal async Task<ExportAllSummary> ExportAllToAsync(string folder)
    {
        var empty = new ExportAllSummary(0, 0, 0, false, []);
        if (IsExportingAll || _disposed) return empty;

        IsExportingAll = true;
        DismissExportAll();
        _exportAllLog.Clear();
        _exportAllCts = new CancellationTokenSource();
        var token = _exportAllCts.Token;
        var format = Shared.ExportFormat;
        var options = new ExportOptions
        {
            FileFormat = format,
            Format = ExportViewModel.DefaultCsvFormat,
            IncludeRawData = false,
            IncludeSummary = false,
            SplitFiles = false,
        };

        var files = new List<string>();
        var details = new List<string>();
        int saved = 0, failed = 0, skipped = 0;
        var cancelled = false;
        var watchAll = Stopwatch.StartNew();
        try
        {
            ExportAllProgressValue = 0;
            IsExportAllIndeterminate = true;
            ExportAllProgressText = Lang.T("Instantané des onglets…", "Reading the tabs…");

            // 1. Instantanés (à l'instant de l'export, les tests continuent)
            var jobs = new List<ExportAllJob>();
            foreach (var tab in Tabs.ToArray())
            {
                if (!HasExportData(tab)) continue;
                var job = ExportAllJob.Create(tab, _services, _multiServices.MultiReport, options);
                if (job is null)
                {
                    failed++;
                    var line = Lang.T($"« {tab.Title} » : export impossible, instantané indisponible.",
                        $"“{tab.Title}”: export failed, the tab's data could not be read.");
                    details.Add(line);
                    Log($"PacketWatch : tout exporter · onglet « {tab.Title} » · échec : instantané indisponible");
                    continue;
                }

                if (!job.HasData)
                {
                    skipped++;
                    details.Add(Lang.T($"« {tab.Title} » : rien à exporter (aucune mesure).",
                        $"“{tab.Title}”: nothing to export (no measurement)."));
                    Log($"PacketWatch : tout exporter · onglet « {tab.Title} » · ignoré : rien à exporter");
                    continue;
                }

                jobs.Add(job);
            }

            // 2. « Réseaux à proximité » : un seul relevé, partagé par tous les fichiers de test (Excel)
            NearbySnapshot? nearby = null;
            var firstTest = jobs.FirstOrDefault(j => j.TestSource is not null);
            if (format == ExportFileFormat.Excel && firstTest is not null)
            {
                ExportAllProgressText = Lang.T("Relevé des réseaux à proximité…", "Reading nearby networks…");
                var capture = await _services.NearbyCapture.CaptureAsync(firstTest.TestSource!, token);
                nearby = capture.Snapshot;
                Log($"PacketWatch : tout exporter · relevé « Réseaux à proximité » partagé par {jobs.Count(j => j.TestSource is not null)} "
                    + $"fichier(s) de test ({capture.Describe()})");
            }

            // 3. Un fichier par onglet
            long total = Math.Max(1, jobs.Sum(j => Math.Max(1, j.EstimatedRows)));
            long done = 0;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IsExportAllIndeterminate = false;
            for (var i = 0; i < jobs.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var job = jobs[i];
                var path = UniquePath(folder, job.SuggestedName, used);
                var name = Path.GetFileName(path);
                var index = i;
                var before = done;
                ExportAllProgressText = Lang.T($"Fichier {i + 1}/{jobs.Count} : {name}", $"File {i + 1}/{jobs.Count}: {name}");
                ExportAllProgressValue = before * 100.0 / total;
                var progress = new Progress<ExportProgress>(p =>
                {
                    if (!IsExportingAll || p.TotalRows <= 0) return;
                    var current = Math.Min(p.RowsWritten, Math.Max(1, job.EstimatedRows));
                    ExportAllProgressValue = Math.Min(100, (before + current) * 100.0 / total);
                    ExportAllProgressText = Lang.T($"Fichier {index + 1}/{jobs.Count} : {name} · {(int)ExportAllProgressValue} %",
                        $"File {index + 1}/{jobs.Count}: {name} · {(int)ExportAllProgressValue}%");
                });

                try { ExportAllFileStarting?.Invoke(i); }
                catch (Exception ex) { Trace.TraceError("PacketWatch UI : {0}", ex); }

                var watch = Stopwatch.StartNew();
                ExportResult result;
                try
                {
                    result = await job.ExportAsync(path, nearby, progress, token);
                }
                catch (OperationCanceledException)
                {
                    result = new ExportResult(ExportError.Cancelled, [], 0);
                }
                catch (Exception ex)
                {
                    result = new ExportResult(ExportError.Unexpected, [], 0, ex.ToString());
                }

                done += Math.Max(1, job.EstimatedRows);
                var elapsed = watch.ElapsedMilliseconds;
                if (result.Error == ExportError.Cancelled)
                {
                    Log($"PacketWatch : tout exporter · onglet « {job.Title} » · {path} · annulé ({elapsed} ms)");
                    cancelled = true;
                    break;
                }

                if (result.Success)
                {
                    saved++;
                    files.AddRange(result.Files);
                    details.Add(Lang.T($"« {job.Title} » → {name} ({DisplayFormat.Count(result.RowsWritten)} lignes)",
                        $"“{job.Title}” → {name} ({DisplayFormat.Count(result.RowsWritten)} rows)"));
                    Log($"PacketWatch : tout exporter · onglet « {job.Title} » · {path} · {result.RowsWritten} lignes · "
                        + $"{ExportViewModel.Size(ExportViewModel.FilesSize(result.Files))} · {elapsed} ms · réussi");
                    job.MarkExported(result);
                }
                else
                {
                    failed++;
                    if (result.Detail is not null) Trace.TraceError("PacketWatch UI : tout exporter ({0}) : {1}", result.Error, result.Detail);
                    details.Add(Lang.T($"« {job.Title} » : {ExportErrorMessage(result.Error)}",
                        $"“{job.Title}”: {ExportErrorMessage(result.Error)}"));
                    Log($"PacketWatch : tout exporter · onglet « {job.Title} » · {path} · {elapsed} ms · échec : {result.Error}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            Trace.TraceError("PacketWatch UI : tout exporter : {0}", ex);
            failed++;
            details.Add(Lang.T("Erreur inattendue : export interrompu (détail dans le journal).",
                "Unexpected error: export interrupted (details in the log)."));
        }
        finally
        {
            _exportAllCts?.Dispose();
            _exportAllCts = null;
            IsExportingAll = false;
            IsExportAllIndeterminate = false;
            ExportAllProgressText = "";
        }

        var summary = new ExportAllSummary(saved, failed, skipped, cancelled, files);
        var text = SummaryText(summary);
        Log($"PacketWatch : tout exporter · {folder} · {text} · {watchAll.ElapsedMilliseconds} ms");
        if (!_disposed)
        {
            var tooltip = string.Join(Environment.NewLine, details.Prepend(Lang.T($"Dossier : {folder}", $"Folder: {folder}")));
            ShowExportAllMessage($"{DateTime.Now:HH:mm:ss} — {text}", tooltip, failures: failed > 0);
        }

        return summary;
    }

    /// <summary>« Tout exporter : 3 fichiers enregistrés, 1 échec · 1 onglet sans données · annulé ».</summary>
    internal static string SummaryText(ExportAllSummary s)
    {
        var text = Lang.T($"Tout exporter : {Plural(s.Saved, "fichier enregistré", "fichiers enregistrés")}, {Plural(s.Failed, "échec", "échecs")}",
            $"Export all: {Plural(s.Saved, "file saved", "files saved")}, {Plural(s.Failed, "failure", "failures")}");
        if (s.Skipped > 0) text += $" · {Lang.T(Plural(s.Skipped, "onglet sans données", "onglets sans données"), Plural(s.Skipped, "tab without data", "tabs without data"))}";
        if (s.Cancelled) text += Lang.T(" · annulé (fichiers déjà écrits conservés)",
            " · canceled (files already written are kept)");
        return text;
    }

    private static string Plural(int n, string one, string many) => n == 1 || (n == 0 && !Lang.IsEnglish) ? $"{n} {one}" : $"{n} {many}";

    /// <summary>Nom proposé, ou <c>nom_2.ext</c>, <c>nom_3.ext</c>… s'il existe déjà dans le dossier ou a déjà servi.</summary>
    internal static string UniquePath(string folder, string fileName, ISet<string> used)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var n = 1; ; n++)
        {
            var name = n == 1 ? fileName : $"{stem}_{n}{ext}";
            var path = Path.Combine(folder, name);
            if (used.Contains(name) || File.Exists(path) || Directory.Exists(path)) continue;
            used.Add(name);
            return path;
        }
    }

    private void Log(string line)
    {
        _exportAllLog.Add(line);
        Trace.TraceInformation("{0}", line);
    }

    /// <summary>Un fichier de « Tout exporter… » : instantané d'un onglet, écrivain du Core, marquage « exporté ».</summary>
    private abstract class ExportAllJob
    {
        protected ExportAllJob(string title, ExportOptions options)
        {
            Title = title;
            Options = options;
        }

        public string Title { get; }
        protected ExportOptions Options { get; }
        public abstract bool HasData { get; }
        public abstract long EstimatedRows { get; }
        public abstract string SuggestedName { get; }
        public virtual ExportSource? TestSource => null;
        public abstract Task<ExportResult> ExportAsync(string path, NearbySnapshot? nearby, IProgress<ExportProgress> progress, CancellationToken ct);
        public abstract void MarkExported(ExportResult result);

        /// <summary>Instantané de l'onglet ; <c>null</c> si impossible.</summary>
        public static ExportAllJob? Create(TabViewModel tab, TestTabServices services, XlsxMultiReportExporter multiReport, ExportOptions options)
        {
            try
            {
                switch (tab)
                {
                    case TestTabViewModel t when t.ExportSession is { Info: not null } s:
                        var source = services.Exporter.Capture(s);
                        return source is null ? null : new TestJob(t, s, source, services, options);
                    case MultiTargetTabViewModel m when m.ExportSession is { Info: not null } ms:
                        var multi = multiReport.Capture(ms);
                        return multi is null ? null : new MultiJob(m, ms, multi, multiReport, options);
                    default:
                        return null;
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError("PacketWatch UI : tout exporter, instantané de « {0} » : {1}", tab.Title, ex);
                return null;
            }
        }
    }

    private sealed class TestJob : ExportAllJob
    {
        private readonly TestTabViewModel _tab;
        private readonly IMonitoringSession _session;
        private readonly ExportSource _source;
        private readonly TestTabServices _services;

        public TestJob(TestTabViewModel tab, IMonitoringSession session, ExportSource source, TestTabServices services, ExportOptions options)
            : base(tab.Title, options)
        {
            _tab = tab;
            _session = session;
            _source = source;
            _services = services;
            if (options.FileFormat == ExportFileFormat.Excel)
            {
                var e = services.Report.Estimate(source, options);
                HasData = e.GridRows > 0;
                EstimatedRows = e.TotalRows;
            }
            else
            {
                var e = services.Exporter.Estimate(source, options);
                HasData = e.TotalRows > 0;
                EstimatedRows = e.TotalRows;
            }
        }

        public override bool HasData { get; }
        public override long EstimatedRows { get; }
        public override ExportSource TestSource => _source;

        public override string SuggestedName => Options.FileFormat == ExportFileFormat.Excel
            ? _services.Report.SuggestFileName(_source.Info)
            : _services.Exporter.SuggestFileName(_source.Info);

        public override Task<ExportResult> ExportAsync(string path, NearbySnapshot? nearby, IProgress<ExportProgress> progress, CancellationToken ct) =>
            Options.FileFormat == ExportFileFormat.Excel
                ? _services.Report.ExportAsync(_source with { Nearby = nearby }, Options, path, progress, ct)
                : _services.Exporter.ExportAsync(_source, Options, path, null, progress, ct);

        public override void MarkExported(ExportResult result) => _tab.MarkExported(_session, result);
    }

    private sealed class MultiJob : ExportAllJob
    {
        private readonly MultiTargetTabViewModel _tab;
        private readonly IMultiTargetSession _session;
        private readonly MultiExportSource _source;
        private readonly XlsxMultiReportExporter _report;

        public MultiJob(MultiTargetTabViewModel tab, IMultiTargetSession session, MultiExportSource source, XlsxMultiReportExporter report,
                        ExportOptions options)
            : base(tab.Title, options)
        {
            _tab = tab;
            _session = session;
            _source = source;
            _report = report;
            var e = report.Estimate(source, options);
            HasData = options.FileFormat == ExportFileFormat.Excel ? e.GridRows > 0 || e.EventRows > 0 : e.DataRows > 0;
            EstimatedRows = e.TotalRows;
        }

        public override bool HasData { get; }
        public override long EstimatedRows { get; }
        public override string SuggestedName => _report.SuggestFileName(_source.Info, Options.FileFormat);

        public override Task<ExportResult> ExportAsync(string path, NearbySnapshot? nearby, IProgress<ExportProgress> progress, CancellationToken ct) =>
            _report.ExportAsync(_source, Options, path, progress, ct);

        public override void MarkExported(ExportResult result) => _tab.MarkExported(_session, result);
    }
}
