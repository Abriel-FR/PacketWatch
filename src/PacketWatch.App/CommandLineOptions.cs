using PacketWatch.Core.Localization;
using System.Globalization;
using PacketWatch.Core.Probing;

namespace PacketWatch.App;

/// <summary>
/// Ligne de commande (dossier §6.4) :
/// <c>PacketWatch.exe [destination] [--interval 100|200|500|1000] [--timeout &lt;ms&gt;] [-4 | -6] [--no-path] [--no-host] [--interface &lt;nom|index&gt;]</c>.
/// Une option invalide produit un avertissement affiché dans la fenêtre ; la valeur par défaut est conservée
/// et le lancement n'est jamais bloqué. Reprend les règles du prototype console (lot 5), sans <c>--plain</c>.
/// Lot 25 : <c>--interface &lt;nom|index&gt;</c> impose la carte (seul moyen avant la liste « Interface » du lot 26 ; la carte est
/// recherchée au lancement par la fenêtre) ; option cachée <c>--ping-dotnet</c> (absente de l'aide) : envoi .NET forcé.
/// Lot 27 : <c>--no-host</c> désactive le relevé du poste (événements de la carte) pour tous les onglets.
/// </summary>
public sealed record CommandLineOptions(
    string? Destination,
    int IntervalMs,
    int TimeoutMs,
    AddressFamilyPreference Family,
    bool ShowHelp,
    IReadOnlyList<string> Warnings,
    bool NoPath = false,
    string? Interface = null,
    bool PingDotNet = false,
    bool NoHost = false,
    bool IntervalSpecified = false)
{
    public static string Usage => Lang.T(
            """
            PacketWatch.exe [destination] [--interval 100|200|500|1000] [--timeout <ms>] [-4 | -6] [--no-path]
                            [--no-host] [--interface <nom|index>]

              destination   IPv4, IPv6 ou nom d'hôte : le test démarre immédiatement ; fichier .pwtest : le test est rouvert
              --interval    Intervalle entre deux pings, en ms (défaut 200, puis dernier choix)
              --timeout     Délai d'attente d'une réponse, en ms, de 1 à 60000 (défaut 1000)
              -4 / -6       Force la famille d'adresses (IPv4 / IPv6)
              --no-path     Désactive le relevé du chemin réseau pour ce lancement
              --no-host     Désactive le relevé du poste (événements de la carte réseau) pour ce lancement
              --interface   Impose la carte réseau (nom, ex. « Ethernet », ou index) ; Windows uniquement
            """,
            """
            PacketWatch.exe [destination] [--interval 100|200|500|1000] [--timeout <ms>] [-4 | -6] [--no-path]
                            [--no-host] [--interface <name|index>]

              destination   IPv4, IPv6 or host name: the test starts immediately; .pwtest file: the test is opened
              --interval    Interval between two pings, in ms (default 200, then your last choice)
              --timeout     Time to wait for a reply, in ms, from 1 to 60000 (default 1000)
              -4 / -6       Forces the address family (IPv4 / IPv6)
              --no-path     Disables network path readings for this launch
              --no-host     Disables computer monitoring (network card events) for this launch
              --interface   Forces the network card (name, e.g. “Ethernet”, or index); Windows only
            """);

    public static CommandLineOptions Default { get; } = new(
        null, ProbeOptions.DefaultIntervalMs, ProbeOptions.DefaultTimeoutMs, AddressFamilyPreference.Any, false, []);

    public static CommandLineOptions Parse(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0) return Default;

        string? destination = null;
        var interval = ProbeOptions.DefaultIntervalMs;
        var intervalSpecified = false;
        var timeout = ProbeOptions.DefaultTimeoutMs;
        var family = AddressFamilyPreference.Any;
        var help = false;
        var noPath = false;
        var noHost = false;
        string? itf = null;
        var pingDotNet = false;
        var warnings = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg)) continue;

            var name = arg;
            string? inline = null;
            var eq = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = arg[..eq];
                inline = arg[(eq + 1)..];
            }

            switch (name.ToLowerInvariant())
            {
                case "-h" or "--help" or "-?" or "/?":
                    help = true;
                    break;

                case "--no-path":
                    noPath = true;
                    break;

                case "--no-host":
                    noHost = true;
                    break;

                case "--ping-dotnet":
                    pingDotNet = true;
                    break;

                case "--interface":
                    if (TryText(args, ref i, inline, name, warnings, out var text))
                    {
                        if (itf is not null && !string.Equals(itf, text, StringComparison.OrdinalIgnoreCase))
                            warnings.Add(Lang.T("Option --interface répétée : la dernière est retenue.",
                                "Option --interface repeated: the last one is used."));
                        itf = text;
                    }
                    break;

                case "-4" or "-6":
                    var wanted = name == "-4" ? AddressFamilyPreference.IPv4Only : AddressFamilyPreference.IPv6Only;
                    if (family != AddressFamilyPreference.Any && family != wanted)
                        warnings.Add(Lang.T("Options -4 et -6 incompatibles : la dernière est retenue.",
                            "Options -4 and -6 are incompatible: the last one is used."));
                    family = wanted;
                    break;

                case "--interval" or "-i":
                    if (TryValue(args, ref i, inline, name, warnings, out var iv))
                    {
                        if (ProbeOptions.AllowedIntervalsMs.Contains(iv)) interval = iv;
                        else warnings.Add(Lang.T($"Intervalle {iv} ms non admis (100, 200, 500 ou 1000) : {interval} ms utilisé.",
                            $"Interval {iv} ms not allowed (100, 200, 500 or 1000): {interval} ms used."));
                        intervalSpecified = true;   // même refusée : l'intervalle annoncé doit être celui utilisé
                    }
                    break;

                case "--timeout" or "-w":
                    if (TryValue(args, ref i, inline, name, warnings, out var tv))
                    {
                        if (tv is >= 1 and <= 60000) timeout = tv;
                        else warnings.Add(Lang.T($"Timeout {tv} ms hors limites (1 à 60000) : {timeout} ms utilisé.",
                            $"Timeout {tv} ms out of range (1 to 60000): {timeout} ms used."));
                    }
                    break;

                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                        warnings.Add(Lang.T($"Option inconnue ignorée : {arg}", $"Unknown option ignored: {arg}"));
                    else if (destination is null)
                        destination = arg.Trim();
                    else
                        warnings.Add(Lang.T($"Argument ignoré : {arg}", $"Argument ignored: {arg}"));
                    break;
            }
        }

        return new CommandLineOptions(destination, interval, timeout, family, help, warnings, noPath, itf, pingDotNet, noHost,
                                      intervalSpecified);
    }

    private static bool TryText(IReadOnlyList<string> args, ref int i, string? inline, string name,
                                List<string> warnings, out string value)
    {
        var raw = inline;
        if (raw is null && i + 1 < args.Count && !args[i + 1].StartsWith('-'))
            raw = args[++i];

        value = raw?.Trim() ?? "";
        if (value.Length > 0) return true;

        warnings.Add(Lang.T($"Valeur manquante pour {name} : option ignorée.", $"Missing value for {name}: option ignored."));
        return false;
    }

    private static bool TryValue(IReadOnlyList<string> args, ref int i, string? inline, string name,
                                 List<string> warnings, out int value)
    {
        var raw = inline;
        if (raw is null && i + 1 < args.Count && !args[i + 1].StartsWith('-'))
            raw = args[++i];

        if (raw is not null && int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        warnings.Add(raw is null
            ? Lang.T($"Valeur manquante pour {name} : option ignorée.", $"Missing value for {name}: option ignored.")
            : Lang.T($"Valeur invalide pour {name} : « {raw} » ignoré.", $"Invalid value for {name}: “{raw}” ignored."));
        value = 0;
        return false;
    }
}
