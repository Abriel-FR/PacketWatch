using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PacketWatch.V3Check;

/// <summary>Écrit chaque ligne à la fois dans la console et dans le fichier de sortie.</summary>
internal sealed class Report : IDisposable
{
    private readonly StreamWriter _file;

    public Report(string directory, string baseName)
    {
        Directory = directory;
        BaseName = baseName;
        FilePath = Path.Combine(directory, baseName + ".txt");
        _file = new StreamWriter(FilePath, false, new UTF8Encoding(true));
    }

    public string Directory { get; }

    public string BaseName { get; }

    public string FilePath { get; }

    /// <summary>Dossier annexe (fichiers .bin, index.json) : out/&lt;BaseName&gt;/.</summary>
    public string ArtifactDirectory => Path.Combine(Directory, BaseName);

    public void Line(string text = "")
    {
        Console.WriteLine(text);
        _file.WriteLine(text);
        _file.Flush();
    }

    public void Title(string text)
    {
        Line();
        Line(text);
        Line(new string('─', Math.Max(40, text.Length)));
    }

    public void Dispose() => _file.Dispose();
}

internal static class Output
{
    /// <summary>tools/PacketWatch.V3Check/out si le projet est trouvé en remontant, sinon out/ à côté de l'exe.</summary>
    public static string LocateDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PacketWatch.V3Check.csproj")))
            {
                return Ensure(Path.Combine(dir.FullName, "out"));
            }
        }

        return Ensure(Path.Combine(AppContext.BaseDirectory, "out"));

        static string Ensure(string path)
        {
            System.IO.Directory.CreateDirectory(path);
            return path;
        }
    }

    /// <summary>Crée le rapport, écrit l'en-tête, exécute le corps et consigne toute exception dans le fichier.</summary>
    public static async Task<int> RunAsync(string outDir, string command, string? detail, Func<Report, Task> body)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var name = string.Join('_', new[] { command, detail, Safe(Environment.MachineName), stamp }.Where(s => !string.IsNullOrEmpty(s)));
        using var report = new Report(outDir, name);
        WriteHeader(report, command);
        var code = 0;
        try
        {
            await body(report);
        }
        catch (Exception ex)
        {
            report.Title("EXCEPTION NON PRÉVUE");
            report.Line(ex.ToString());
            code = 2;
        }

        report.Line();
        report.Line($"Sortie : {report.FilePath}");
        return code;
    }

    public static string Safe(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(invalid.Contains(c) || c is ':' or '%' or ' ' || char.IsControl(c) ? '_' : c);
        }

        var s = sb.ToString();
        return s.Length > 40 ? s[..40] : s;
    }

    public static string Mac(byte[] bytes) =>
        bytes.Length == 0 ? "—" : string.Join(":", bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>Indicateurs utiles au futur filtre : diffusion, multicast, adresse localement administrée.</summary>
    public static string MacFlags(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.All(b => b == 0))
        {
            return "vide";
        }

        if (bytes.All(b => b == 0xFF))
        {
            return "diffusion";
        }

        var flags = new List<string>();
        if ((bytes[0] & 0x01) != 0)
        {
            flags.Add("multicast");
        }

        if ((bytes[0] & 0x02) != 0)
        {
            flags.Add("locale (aléatoire possible)");
        }

        return string.Join(", ", flags);
    }

    /// <summary>IP source choisie par la table de routage (socket UDP connectée, rien n'est émis).</summary>
    public static IPAddress? SourceFor(IPAddress destination)
    {
        try
        {
            using var socket = new Socket(destination.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(destination, 53);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    public static NetworkInterface? InterfaceFor(IPAddress source) =>
        NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(source)));

    public static string RunProcess(string file, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("processus non démarré");
            var text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return text.Trim();
        }
        catch (Exception ex)
        {
            return $"(échec de « {file} {arguments} » : {ex.GetType().Name} — {ex.Message})";
        }
    }

    private static void WriteHeader(Report r, string command)
    {
        r.Line($"PacketWatch.V3Check — {command}");
        r.Line(new string('═', 60));
        r.Line($"Date        : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        r.Line($"Machine     : {Environment.MachineName}");
        r.Line($"Système     : {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        if (OperatingSystem.IsWindows())
        {
            const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            r.Line($"Windows     : {Reg(Registry.LocalMachine, nt, "ProductName")} · {Reg(Registry.LocalMachine, nt, "DisplayVersion") ?? Reg(Registry.LocalMachine, nt, "ReleaseId")} · build {Reg(Registry.LocalMachine, nt, "CurrentBuild")}.{Reg(Registry.LocalMachine, nt, "UBR")} · {Reg(Registry.LocalMachine, nt, "InstallationType")}");
        }

        r.Line($"Processus   : {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}");
        r.Line($"Élevé/admin : {(Environment.IsPrivilegedProcess ? "OUI (relancer sans droits admin pour le sondage)" : "non")}");
        r.Line($"Commande    : {string.Join(' ', Environment.GetCommandLineArgs().Skip(1))}");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string? Reg(RegistryKey root, string path, string name)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name)?.ToString();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return $"(illisible : {ex.GetType().Name})";
        }
    }
}
