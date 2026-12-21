using System.Globalization;
using PacketWatch.Core.Probing;

namespace PacketWatch.Prototype;

/// <summary>
/// Ligne de commande (dossier §6.4) : une option invalide produit un avertissement
/// et la valeur par défaut est conservée, sans bloquer le lancement.
/// </summary>
internal sealed record CommandLine(
    string? Destination,
    ProbeOptions Probe,
    AddressFamilyPreference Family,
    bool Plain,
    bool ShowHelp,
    IReadOnlyList<string> Warnings)
{
    public const string Usage =
        """
        Usage : PacketWatch.Prototype [destination] [--interval 100|200|500|1000] [--timeout <ms>] [-4 | -6] [--plain]

          destination   IPv4, IPv6 ou nom d'hôte (demandé au lancement si absent)
          --interval    Intervalle entre deux pings, en ms (défaut 200)
          --timeout     Délai d'attente d'une réponse, en ms, de 1 à 60000 (défaut 1000)
          -4 / -6       Force la famille d'adresses
          --plain       Sortie texte simple, sans couleur ni zone en direct

        Touches pendant le test : P pause/reprise · Q, Échap ou Ctrl+C arrêter
        """;

    public static CommandLine Parse(IReadOnlyList<string> args)
    {
        string? destination = null;
        int interval = ProbeOptions.DefaultIntervalMs;
        int timeout = ProbeOptions.DefaultTimeoutMs;
        var family = AddressFamilyPreference.Any;
        bool plain = false, help = false;
        var warnings = new List<string>();

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            string name = arg;
            string? inline = null;
            int eq = arg.IndexOf('=');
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

                case "-4":
                case "-6":
                    var wanted = name == "-4" ? AddressFamilyPreference.IPv4Only : AddressFamilyPreference.IPv6Only;
                    if (family != AddressFamilyPreference.Any && family != wanted)
                        warnings.Add("Options -4 et -6 incompatibles : la dernière est retenue.");
                    family = wanted;
                    break;

                case "--plain":
                    plain = true;
                    break;

                case "--interval" or "-i":
                    if (TryValue(args, ref i, inline, name, warnings, out int iv))
                    {
                        if (ProbeOptions.AllowedIntervalsMs.Contains(iv)) interval = iv;
                        else warnings.Add($"Intervalle {iv} ms non admis (100, 200, 500 ou 1000) : {interval} ms utilisé.");
                    }
                    break;

                case "--timeout" or "-w":
                    if (TryValue(args, ref i, inline, name, warnings, out int tv))
                    {
                        if (tv is >= 1 and <= 60000) timeout = tv;
                        else warnings.Add($"Timeout {tv} ms hors limites (1 à 60000) : {timeout} ms utilisé.");
                    }
                    break;

                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                        warnings.Add($"Option inconnue ignorée : {arg}");
                    else if (destination is null)
                        destination = arg;
                    else
                        warnings.Add($"Argument ignoré : {arg}");
                    break;
            }
        }

        var probe = new ProbeOptions { IntervalMs = interval, TimeoutMs = timeout };
        return new CommandLine(destination, probe, family, plain, help, warnings);
    }

    private static bool TryValue(IReadOnlyList<string> args, ref int i, string? inline, string name, List<string> warnings, out int value)
    {
        string? raw = inline;
        if (raw is null && i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            raw = args[++i];

        if (raw is not null && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;

        warnings.Add(raw is null ? $"Valeur manquante pour {name} : option ignorée." : $"Valeur invalide pour {name} : « {raw} » ignoré.");
        value = 0;
        return false;
    }
}
