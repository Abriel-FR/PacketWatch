using System.Globalization;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Service;

/// <summary>Motif de refus de la saisie, avant tout envoi.</summary>
public enum ServiceInputError
{
    None,
    /// <summary>Champ vide.</summary>
    Empty,
    /// <summary>Ni une adresse IP, ni un nom d'hôte, ni une adresse <c>https://</c>.</summary>
    InvalidHost,
    /// <summary>Port absent ou hors de 1 à 65535.</summary>
    InvalidPort,
}

/// <summary>Service à tester : hôte (nom ou IP, sans crochets), port, et étape HTTPS demandée ou non.</summary>
public sealed record ServiceTarget(string Host, int Port, bool UsesHttps)
{
    public const int DefaultPort = 443;

    private const string HttpsScheme = "https://";
    private const string HttpScheme = "http://";

    /// <summary>« exemple.fr:443 », « [2001:db8::1]:443 ».</summary>
    public string Label => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    /// <summary>
    /// Lit la saisie : <c>nom</c>, <c>IP</c>, <c>nom:port</c>, <c>[IPv6]:port</c> ou une adresse web copiée du navigateur.
    /// Un port ou un <c>https://</c> écrit dans l'adresse l'emporte sur le champ « Port ». L'étape HTTPS concerne les adresses
    /// <c>https://</c> et les ports 443 et 8443. Rend <c>null</c> et le motif si la saisie est invalide.
    /// </summary>
    public static ServiceTarget? Parse(string? address, string? portField, out ServiceInputError error)
    {
        var text = address?.Trim() ?? "";
        error = ServiceInputError.Empty;
        if (text.Length == 0) return null;

        bool? https = null;
        if (text.StartsWith(HttpsScheme, StringComparison.OrdinalIgnoreCase)) https = true;
        else if (text.StartsWith(HttpScheme, StringComparison.OrdinalIgnoreCase)) https = false;
        if (https is { } secure)
        {
            text = text[(secure ? HttpsScheme : HttpScheme).Length..];
            var end = text.IndexOfAny(['/', '?', '#']);
            if (end >= 0) text = text[..end];
        }

        var (host, port) = SplitPort(text);
        if (text.Contains('/')   // « ftp://… » : l'adresse est en cause, pas le port
            || DestinationResolver.Parse(host, out var literal, out var name) == DestinationResolver.InputKind.Invalid)
        {
            error = ServiceInputError.InvalidHost;
            return null;
        }

        port ??= https switch
        {
            true => "443",
            false => "80",
            null => portField?.Trim() ?? "",
        };
        if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 65535)
        {
            error = ServiceInputError.InvalidPort;
            return null;
        }

        error = ServiceInputError.None;
        return new ServiceTarget(literal?.ToString() ?? name!, number, https ?? number is 443 or 8443);
    }

    /// <summary>Sépare <c>hôte:port</c> ; une IPv6 sans crochets n'a pas de port.</summary>
    private static (string Host, string? Port) SplitPort(string text)
    {
        var colon = text.LastIndexOf(':');
        if (colon < 0) return (text, null);
        var bracketed = text.StartsWith('[');
        if (bracketed ? text[colon - 1] != ']' : text.IndexOf(':') != colon) return (text, null);
        return (text[..colon], text[(colon + 1)..]);
    }
}
