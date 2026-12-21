using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using PacketWatch.Core.Nearby;

namespace PacketWatch.App.Diagnostics;

/// <summary>
/// Journal technique local (dossier §7) : <c>%TEMP%\PacketWatch\PacketWatch-aaaammjj.log</c>.
/// </summary>
/// <remarks>
/// <para>Reçoit tout ce qui passe par <see cref="Trace"/> (les <c>Trace.TraceError</c> du Core et de l'App, les
/// avertissements Avalonia de <c>LogToTrace</c>) grâce à <see cref="FileLogTraceListener"/>, plus les exceptions
/// interceptées par les filets de sécurité de <c>Program</c> et <c>App</c>.</para>
/// <para>Ne lève jamais d'exception : si le dossier n'est pas inscriptible, le journal se désactive et l'outil
/// continue sans lui. Volume borné : un fichier par jour, 2 Mo au plus, messages identiques consécutifs regroupés,
/// fichiers de plus de 14 jours supprimés au lancement.</para>
/// </remarks>
public static class FileLog
{
    /// <summary>Taille maximale d'un fichier journal (un par jour).</summary>
    public const long MaxFileBytes = 2 * 1024 * 1024;

    /// <summary>Âge au-delà duquel les anciens journaux sont supprimés au lancement.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(14);

    private const string FilePrefix = "PacketWatch-";
    private const string FileExtension = ".log";
    private const int MaxConsecutiveFailures = 3;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object Gate = new();
    private static readonly object Marker = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Exception, object> Reported = new();

    private static string? _folder;
    private static bool _enabled;
    private static int _failures;
    private static string? _currentPath;
    private static long _currentSize;
    private static bool _currentFull;
    private static string? _lastBody;
    private static int _repeats;

    /// <summary>Dossier par défaut : <c>%TEMP%\PacketWatch</c> (sous Linux : <c>/tmp/PacketWatch</c>).</summary>
    public static string DefaultFolder => Path.Combine(Path.GetTempPath(), "PacketWatch");

    /// <summary>Dossier du journal (celui passé à <see cref="Initialize"/>, sinon le dossier par défaut).</summary>
    public static string Folder => _folder ?? DefaultFolder;

    /// <summary>Vrai si le journal est initialisé et écrit sans erreur.</summary>
    public static bool IsEnabled { get { lock (Gate) return _enabled; } }

    /// <summary>Fichier du jour.</summary>
    public static string CurrentFile => Path.Combine(Folder, FileNameFor(DateTime.Now));

    /// <summary>
    /// Crée le dossier, purge les anciens journaux, écrit l'en-tête de lancement et branche le journal sur
    /// <see cref="Trace"/>. Sans effet si déjà initialisé. Ne lève jamais d'exception.
    /// </summary>
    /// <param name="folder">Dossier du journal ; <c>null</c> = <see cref="DefaultFolder"/>.</param>
    /// <param name="args">Arguments de lancement, recopiés dans l'en-tête.</param>
    public static void Initialize(string? folder = null, IReadOnlyList<string>? args = null)
    {
        lock (Gate)
        {
            if (_enabled) return;
            try
            {
                _folder = folder ?? DefaultFolder;
                Directory.CreateDirectory(_folder);
                _enabled = true;
                _failures = 0;
            }
            catch (Exception)
            {
                _enabled = false;
                return;
            }
        }

        Purge();
        Write(TraceEventType.Information, BuildHeader(args));

        try
        {
            if (!Trace.Listeners.OfType<FileLogTraceListener>().Any())
                Trace.Listeners.Add(new FileLogTraceListener());
        }
        catch (Exception)
        {
            // Sans écouteur, seules les exceptions des filets de sécurité seront journalisées.
        }
    }

    /// <summary>Écrit l'arrêt du programme et le décompte d'un éventuel message répété.</summary>
    public static void Shutdown()
    {
        Write(TraceEventType.Information, "Fermeture de PacketWatch.");
        lock (Gate)
        {
            FlushRepeatsLocked(DateTime.Now);
            _enabled = false;
        }
    }

    /// <summary>Journalise une exception avec son contexte (pile complète).</summary>
    public static void Error(string context, Exception? exception)
    {
        if (exception is not null) Reported.AddOrUpdate(exception, Marker);
        Write(TraceEventType.Error, exception is null ? context : $"{context} : {exception}");
    }

    /// <summary>
    /// Vrai si toutes les exceptions de <paramref name="exception"/> ont déjà été journalisées par <see cref="Error"/>.
    /// Évite le doublon « tâche non observée » d'une exception déjà interceptée sur le thread UI.
    /// </summary>
    public static bool WasReported(AggregateException exception) =>
        exception.InnerExceptions.Count > 0 &&
        exception.InnerExceptions.All(e => Reported.TryGetValue(e, out _));

    /// <summary>Ajoute une entrée horodatée. Ne lève jamais d'exception.</summary>
    public static void Write(TraceEventType level, string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var now = DateTime.Now;
        var body = $"{LevelLabel(level)} [{Environment.CurrentManagedThreadId}] {Sanitize(message)}";

        lock (Gate)
        {
            if (!_enabled) return;

            // Messages identiques consécutifs (même exception à chaque ping, par exemple) : une seule ligne + un décompte.
            if (string.Equals(body, _lastBody, StringComparison.Ordinal))
            {
                _repeats++;
                return;
            }

            FlushRepeatsLocked(now);
            _lastBody = body;
            AppendLocked(now, $"{Stamp(now)} {body}");
        }
    }

    // ── Écriture (sous verrou) ─────────────────────────────────────────────

    private static void FlushRepeatsLocked(DateTime now)
    {
        if (_repeats == 0) return;
        var repeats = _repeats;
        _repeats = 0;
        AppendLocked(now, $"{Stamp(now)} (message précédent répété {repeats} fois)");
    }

    private static void AppendLocked(DateTime now, string line)
    {
        if (!_enabled) return;
        try
        {
            var path = Path.Combine(Folder, FileNameFor(now));
            if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
            {
                _currentPath = path;
                _currentSize = File.Exists(path) ? new FileInfo(path).Length : 0;
                _currentFull = false;
            }
            if (_currentFull) return;

            var text = line.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", Environment.NewLine, StringComparison.Ordinal)
                       + Environment.NewLine;
            if (_currentSize + Utf8NoBom.GetByteCount(text) > MaxFileBytes)
            {
                text = $"{Stamp(now)} Journal plein ({MaxFileBytes / (1024 * 1024)} Mo) : plus aucune entrée aujourd'hui.{Environment.NewLine}";
                _currentFull = true;
            }

            File.AppendAllText(path, text, Utf8NoBom);
            _currentSize += Utf8NoBom.GetByteCount(text);
            _failures = 0;
        }
        catch (Exception)
        {
            // Disque plein, dossier supprimé, droits… : quelques échecs tolérés, puis le journal se coupe.
            _currentPath = null;
            if (++_failures >= MaxConsecutiveFailures) _enabled = false;
        }
    }

    private static void Purge()
    {
        try
        {
            var limit = DateTime.Now - Retention;
            foreach (var file in Directory.EnumerateFiles(Folder, FilePrefix + "*" + FileExtension))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < limit) File.Delete(file);
                }
                catch (Exception)
                {
                    // Fichier ouvert par une autre instance : il sera supprimé une autre fois.
                }
            }
        }
        catch (Exception)
        {
            // Purge facultative.
        }
    }

    // ── Formats ──────────────────────────────────────────────────────────────

    /// <summary>Retire les caractères de contrôle (un message Avalonia sous Linux contient des NUL de remplissage)
    /// et les espaces en fin de ligne, pour un journal lisible dans n'importe quel éditeur.</summary>
    private static string Sanitize(string message)
    {
        var sb = new StringBuilder(message.Length);
        foreach (var c in message)
        {
            if (c == '\n' || c == '\t' || !char.IsControl(c)) sb.Append(c);
        }
        var lines = sb.ToString().Split('\n');
        for (var i = 0; i < lines.Length; i++) lines[i] = lines[i].TrimEnd();
        return string.Join('\n', lines).TrimEnd();
    }

    private static string FileNameFor(DateTime now) =>
        FilePrefix + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + FileExtension;

    private static string Stamp(DateTime now) => now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static string LevelLabel(TraceEventType level) => level switch
    {
        TraceEventType.Critical => "FATAL ",
        TraceEventType.Error => "ERREUR",
        TraceEventType.Warning => "AVERT.",
        _ => "INFO  ",
    };

    private static string CultureName(CultureInfo culture) => culture.Name.Length == 0 ? "invariante" : culture.Name;

    private static string BuildHeader(IReadOnlyList<string>? args)
    {
        var assembly = typeof(FileLog).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        var plus = version.IndexOf('+');
        if (plus > 0) version = version[..plus];

        var sb = new StringBuilder();
        sb.Append("════ PacketWatch ").Append(version).Append(" — lancement ════").Append('\n');
        sb.Append("  Système    : ").Append(RuntimeInformation.OSDescription).Append(" (")
          .Append(RuntimeInformation.OSArchitecture).Append(')').Append('\n');
        sb.Append("  Runtime    : ").Append(RuntimeInformation.FrameworkDescription).Append(", processus ")
          .Append(RuntimeInformation.ProcessArchitecture).Append('\n');
        sb.Append("  Culture    : ").Append(CultureName(CultureInfo.CurrentCulture)).Append(" / interface ")
          .Append(CultureName(CultureInfo.CurrentUICulture)).Append('\n');
        sb.Append("  Exécutable : ").Append(Environment.ProcessPath ?? "?").Append('\n');
        sb.Append("  Arguments  : ").Append(args is { Count: > 0 } ? string.Join(' ', args) : "(aucun)").Append('\n');
        sb.Append("  Fabricants : ").Append(VendorDatabaseDescription());
        return sb.ToString();
    }

    /// <summary>Lot 18 : présence de la base des fabricants dans l'exe (sans la décompresser).</summary>
    private static string VendorDatabaseDescription()
    {
        try
        {
            using var stream = typeof(MacVendorLookup).Assembly.GetManifestResourceStream(MacVendorDatabaseFormat.ResourceName);
            return stream is null
                ? "base absente (fabricants inconnus)"
                : string.Create(CultureInfo.GetCultureInfo("fr-FR"), $"base embarquée ({stream.Length:N0} octets compressés)");
        }
        catch (Exception)
        {
            return "?";
        }
    }
}

/// <summary>Redirige <see cref="Trace"/> vers <see cref="FileLog"/>.</summary>
public sealed class FileLogTraceListener : TraceListener
{
    private readonly StringBuilder _pending = new();
    private readonly object _gate = new();

    public FileLogTraceListener() : base("PacketWatch.FileLog") { }

    public override bool IsThreadSafe => true;

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
    {
        if (Filter is not null && !Filter.ShouldTrace(eventCache, source, eventType, id, message, null, null, null)) return;
        FileLog.Write(eventType, message);
    }

    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id,
                                    string? format, params object?[]? args)
    {
        if (Filter is not null && !Filter.ShouldTrace(eventCache, source, eventType, id, format, args, null, null)) return;
        string? message;
        try
        {
            message = args is { Length: > 0 } && format is not null
                ? string.Format(CultureInfo.InvariantCulture, format, args)
                : format;
        }
        catch (FormatException)
        {
            message = format;   // message construit par interpolation et contenant des accolades
        }
        FileLog.Write(eventType, message);
    }

    /// <summary>Trace.Write / Trace.WriteLine (journal Avalonia) : regroupés par ligne.</summary>
    public override void Write(string? message)
    {
        if (string.IsNullOrEmpty(message)) return;
        lock (_gate) _pending.Append(message);
    }

    public override void WriteLine(string? message)
    {
        string line;
        lock (_gate)
        {
            _pending.Append(message);
            line = _pending.ToString();
            _pending.Clear();
        }
        FileLog.Write(TraceEventType.Warning, line);
    }
}
