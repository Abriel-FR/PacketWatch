using System.Net;
using System.Net.Sockets;

namespace PacketWatch.Core.Probing;

/// <summary>
/// Résolution de la saisie utilisateur en une adresse unique (dossier §5.2).
/// IP littérale → aucune requête DNS ; nom → une seule requête, ordre de préférence du système conservé.
/// </summary>
/// <remarks>
/// Ne lève jamais d'exception. Une annulation renvoie <see cref="ResolutionError.Failed"/> :
/// l'appelant distingue ce cas en consultant son propre jeton.
/// </remarks>
public sealed class DestinationResolver : IDestinationResolver
{
    /// <summary>Longueur maximale d'un nom DNS (RFC 1035), point final exclu.</summary>
    internal const int MaxHostNameLength = 253;

    private const int MaxLabelLength = 63;

    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _lookup;

    public DestinationResolver()
        : this(static (host, ct) => Dns.GetHostAddressesAsync(host, ct))
    {
    }

    /// <summary>Constructeur de test : <paramref name="lookup"/> remplace la requête DNS.</summary>
    internal DestinationResolver(Func<string, CancellationToken, Task<IPAddress[]>> lookup)
    {
        _lookup = lookup;
    }

    public async Task<ResolutionResult> ResolveAsync(string input, AddressFamilyPreference family, CancellationToken cancellationToken)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return ResolutionResult.Fail(ResolutionError.Empty);
        }

        switch (Parse(text, out var literal, out var host))
        {
            case InputKind.Invalid:
                return ResolutionResult.Fail(ResolutionError.InvalidInput);

            case InputKind.Address:
                return Matches(literal!, family)
                    ? ResolutionResult.Ok(literal!)
                    : ResolutionResult.Fail(ResolutionError.NoAddressForFamily);
        }

        IPAddress[] addresses;
        try
        {
            addresses = await _lookup(host!, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData)
        {
            return ResolutionResult.Fail(ResolutionError.NotFound);
        }
        catch (Exception)
        {
            // DNS injoignable, TryAgain, annulation, ou toute erreur inattendue.
            return ResolutionResult.Fail(ResolutionError.Failed);
        }

        if (addresses is null || addresses.Length == 0)
        {
            return ResolutionResult.Fail(ResolutionError.NotFound);
        }

        foreach (var raw in addresses)
        {
            var address = Normalize(raw);
            if (IsUsable(address) && Matches(address, family))
            {
                return ResolutionResult.Ok(address);
            }
        }

        return ResolutionResult.Fail(ResolutionError.NoAddressForFamily);
    }

    internal enum InputKind
    {
        Invalid,
        Address,
        HostName,
    }

    /// <summary>Classe la saisie (déjà rognée) : IP littérale, nom d'hôte, ou invalide.</summary>
    internal static InputKind Parse(string text, out IPAddress? address, out string? host)
    {
        address = null;
        host = null;

        // IPv6 entre crochets : [2001:db8::1] ou [fe80::1%12]
        if (text.Length > 2 && text[0] == '[' && text[^1] == ']')
        {
            var inner = text[1..^1];
            if (inner.Contains(':') && IPAddress.TryParse(inner, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6)
            {
                address = Normalize(v6);
                return InputKind.Address;
            }

            return InputKind.Invalid;
        }

        if (text.Contains(':'))
        {
            if (IPAddress.TryParse(text, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6)
            {
                address = Normalize(v6);
                return InputKind.Address;
            }

            return InputKind.Invalid;
        }

        if (IsDigitsAndDots(text))
        {
            // On n'accepte que la forme pointée complète (a.b.c.d) : « 10.1 » ou « 3232235777 »,
            // acceptés par IPAddress.TryParse, sont presque toujours des fautes de frappe.
            if (CountDots(text) == 3 && IPAddress.TryParse(text, out var v4) && v4.AddressFamily == AddressFamily.InterNetwork)
            {
                address = v4;
                return InputKind.Address;
            }

            return InputKind.Invalid;
        }

        if (IsValidHostName(text))
        {
            host = text.TrimEnd('.');
            return InputKind.HostName;
        }

        return InputKind.Invalid;
    }

    /// <summary>
    /// Nom d'hôte / FQDN : étiquettes de 1 à 63 caractères (lettres, chiffres, tiret, souligné
    /// toléré pour les noms NetBIOS), sans tiret en bordure, 253 caractères au plus. Un point final est admis.
    /// </summary>
    internal static bool IsValidHostName(string text)
    {
        var name = text.EndsWith('.') ? text[..^1] : text;
        if (name.Length == 0 || name.Length > MaxHostNameLength)
        {
            return false;
        }

        foreach (var label in name.Split('.'))
        {
            if (label.Length == 0 || label.Length > MaxLabelLength || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                {
                    return false;
                }
            }
        }

        // Un nom entièrement numérique (« 1234 », « 10.1.2 ») n'est pas un nom d'hôte.
        return !IsDigitsAndDots(name);
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsUsable(IPAddress address) =>
        address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
        && !address.Equals(IPAddress.Any)
        && !address.Equals(IPAddress.IPv6Any);

    private static bool Matches(IPAddress address, AddressFamilyPreference family) => family switch
    {
        AddressFamilyPreference.IPv4Only => address.AddressFamily == AddressFamily.InterNetwork,
        AddressFamilyPreference.IPv6Only => address.AddressFamily == AddressFamily.InterNetworkV6,
        _ => true,
    };

    private static bool IsDigitsAndDots(string text)
    {
        foreach (var c in text)
        {
            if (!(char.IsAsciiDigit(c) || c == '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static int CountDots(string text)
    {
        var count = 0;
        foreach (var c in text)
        {
            if (c == '.')
            {
                count++;
            }
        }

        return count;
    }
}
