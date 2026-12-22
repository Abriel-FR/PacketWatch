using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.Localization;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Routing;

namespace PacketWatch.Core.Multi;

/// <summary>Passerelle et DNS de la carte utilisée (couloir « Passerelle », fusion avec le DNS). Ajouté au lot 29.</summary>
/// <param name="InterfaceId">Carte lue ; <c>null</c> si introuvable.</param>
/// <param name="Gateway">Passerelle de la famille demandée ; <c>null</c> si aucune.</param>
/// <param name="DnsServers">Serveurs DNS de la carte (toutes familles).</param>
public sealed record CardGateway(string? InterfaceId, IPAddress? Gateway, IReadOnlyList<IPAddress> DnsServers)
{
    public static CardGateway None { get; } = new(null, null, []);

    /// <summary>Vrai si la passerelle est aussi un DNS de la carte.</summary>
    public bool GatewayIsDns => Gateway is { } g && DnsServers.Any(d => MultiTargetBuilder.Same(d, g));
}

/// <summary>Lecture de la passerelle et des DNS de la carte (substituable en test). Ajouté au lot 29.</summary>
public interface IGatewayLocator
{
    /// <summary>
    /// Carte imposée <paramref name="card"/>, sinon carte de la route automatique <paramref name="route"/> ; passerelle de la famille
    /// <paramref name="family"/>. Jamais d'exception (<see cref="CardGateway.None"/>).
    /// </summary>
    CardGateway Locate(RouteInfo? route, SourceInterface? card, AddressFamily family);
}

/// <summary>Implémentation réelle : relevé des cartes du lot 27 (<c>NetworkInterface</c>, Windows et Linux). Ajouté au lot 29.</summary>
public sealed class CardGatewayLocator : IGatewayLocator
{
    private readonly IHostCardReader _cards;

    public CardGatewayLocator()
        : this(new SystemHostCardReader())
    {
    }

    internal CardGatewayLocator(IHostCardReader cards) => _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public CardGateway Locate(RouteInfo? route, SourceInterface? card, AddressFamily family)
    {
        try
        {
            var id = card?.Id ?? (route is null ? null : _cards.FindInterfaceId(route));
            if (id is null || _cards.Read(id) is not { } reading)
            {
                return CardGateway.None;
            }

            var gateway = reading.Gateways.FirstOrDefault(g =>
                g.AddressFamily == family && !g.Equals(IPAddress.Any) && !g.Equals(IPAddress.IPv6Any));
            return new CardGateway(id, gateway, reading.DnsServers);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : passerelle de la carte : {0}", ex.Message);
            return CardGateway.None;
        }
    }
}

/// <summary>Premier saut public vers une cible (couloir « Opérateur »), substituable en test. Ajouté au lot 29.</summary>
public interface IOperatorDiscovery
{
    /// <summary>
    /// Découverte TTL unique vers <paramref name="target"/> ; <paramref name="binding"/> = source de la carte imposée (<c>null</c> :
    /// automatique). Rend le premier saut d'adresse publique avant la destination, <c>null</c> si aucun. Jamais d'exception.
    /// </summary>
    Task<IPAddress?> FindAsync(IPAddress target, SourceBinding? binding, CancellationToken cancellationToken);
}

/// <summary>Découverte du lot 13 (<see cref="PathTracker"/>, TTL 1 à <see cref="PathOptions.MaxHops"/> en parallèle, une fois). Ajouté au lot 29.</summary>
public sealed class PathOperatorDiscovery : IOperatorDiscovery
{
    private readonly Func<SourceBinding?, ITtlPingSender> _senders;
    private readonly PathOptions _options;
    private readonly ISignalClassifier _classifier;

    /// <param name="senders">Envoi à TTL : <c>null</c> = automatique (.NET), sinon lié à la carte (natif).</param>
    /// <param name="options">Délai, taille, nombre de sauts (<see cref="PathOptions"/> par défaut).</param>
    /// <param name="classifier">Adresse publique = profil Internet (<see cref="SignalClassifier.Instance"/> par défaut).</param>
    public PathOperatorDiscovery(Func<SourceBinding?, ITtlPingSender> senders, PathOptions? options = null, ISignalClassifier? classifier = null)
    {
        _senders = senders ?? throw new ArgumentNullException(nameof(senders));
        _options = options ?? new PathOptions();
        _classifier = classifier ?? SignalClassifier.Instance;
    }

    public async Task<IPAddress?> FindAsync(IPAddress target, SourceBinding? binding, CancellationToken cancellationToken)
    {
        try
        {
            var tracker = new PathTracker(_options, _senders(binding), null, _classifier, TimeProvider.System, ownsSender: true, autoRun: false);
            await using (tracker.ConfigureAwait(false))
            {
                tracker.Start(target, TimeProvider.System.GetTimestamp());
                await tracker.RunDiscoveryAsync(cancellationToken).ConfigureAwait(false);
                return FirstPublicHop(tracker.Snapshot(), target, _classifier);
            }
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                Trace.TraceWarning("PacketWatch : découverte de l'opérateur : {0}", ex.Message);
            }

            return null;
        }
    }

    /// <summary>Premier saut (répondant courant) d'adresse publique ; la destination atteinte avant arrête la recherche.</summary>
    internal static IPAddress? FirstPublicHop(PathSnapshot snapshot, IPAddress target, ISignalClassifier classifier)
    {
        foreach (var hop in snapshot.Hops)
        {
            var address = hop.Current?.Address ?? hop.Responders.FirstOrDefault()?.Address;
            if (address is null)
            {
                continue;
            }

            if (MultiTargetBuilder.Same(address, target))
            {
                return null;
            }

            if (classifier.SelectProfile(address).Kind == ThresholdProfileKind.Internet)
            {
                return address;
            }
        }

        return null;
    }
}

/// <summary>Constructeur des couloirs par défaut (plan V3 §A2) et placement des ajouts. Ajouté au lot 29.</summary>
internal static class MultiTargetBuilder
{
    public const string GatewayId = "gw";
    public const string OperatorId = "op";
    public const string InternetId = "net";
    public const string DestinationId = "dst";

    /// <summary>Repère Internet en IPv6 (même opérateur que <see cref="MultiTargetOptions.InternetReference"/>) pour une destination IPv6.</summary>
    public const string InternetReferenceV6 = "2606:4700:4700::1111";

    public static IPAddress InternetFor(AddressFamily family) =>
        IPAddress.Parse(family == AddressFamily.InterNetworkV6 ? InternetReferenceV6 : MultiTargetOptions.InternetReference);

    /// <summary>
    /// Passerelle (fusionnée avec le DNS si même adresse) → Opérateur → Internet → Destination ; une cible identique à une autre
    /// (ou à la destination) n'est pas répétée ; 6 couloirs au plus.
    /// </summary>
    /// <returns>Couloirs et adresses (index alignés).</returns>
    public static List<(LaneDefinition Lane, IPAddress Address)> BuildDefault(
        string destination, IPAddress target, CardGateway gateway, IPAddress? operatorHop)
    {
        var lanes = new List<(LaneDefinition, IPAddress)>();
        void Add(LaneDefinition lane, IPAddress? address)
        {
            if (address is null || Same(address, target) || lanes.Any(l => Same(l.Item2, address)))
            {
                return;
            }

            lanes.Add((lane, address));
        }

        if (gateway.Gateway is { } gw)
        {
            var merged = gateway.GatewayIsDns;
            Add(new LaneDefinition(GatewayId, LaneRole.Gateway, merged ? Lang.T("Passerelle · DNS", "Gateway · DNS") : Lang.T("Passerelle", "Gateway"), gw.ToString())
            {
                MergedWithDns = merged,
            }, gw);
        }

        Add(new LaneDefinition(OperatorId, LaneRole.Operator, Lang.T("Opérateur",
            "Provider"), operatorHop?.ToString() ?? string.Empty), operatorHop);
        var internet = InternetFor(target.AddressFamily);
        Add(new LaneDefinition(InternetId, LaneRole.Internet, "Internet", internet.ToString()), internet);

        while (lanes.Count > MultiTargetOptions.MaxLanes - 1)
        {
            lanes.RemoveAt(lanes.Count - 1);
        }

        var label = destination.Trim();
        lanes.Add((new LaneDefinition(DestinationId, LaneRole.Destination, label, label), target));
        return lanes;
    }

    /// <summary>
    /// Rang de distance : passerelle 0, cible privée ajoutée 1, opérateur 2, Internet 3, cible publique ajoutée 4, destination 5.
    /// </summary>
    public static int Rank(LaneRole role, bool isLan) => role switch
    {
        LaneRole.Gateway => 0,
        LaneRole.Custom when isLan => 1,
        LaneRole.Operator => 2,
        LaneRole.Internet => 3,
        LaneRole.Custom => 4,
        _ => 5,
    };

    /// <summary>Position d'insertion : après le dernier couloir de rang inférieur ou égal (ordre d'ajout conservé à rang égal).</summary>
    public static int InsertIndex(IReadOnlyList<int> ranks, int rank)
    {
        var index = 0;
        for (var i = 0; i < ranks.Count; i++)
        {
            if (ranks[i] <= rank)
            {
                index = i + 1;
            }
        }

        return index;
    }

    public static bool Same(IPAddress a, IPAddress b)
    {
        var x = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
        var y = b.IsIPv4MappedToIPv6 ? b.MapToIPv4() : b;
        return x.AddressFamily == y.AddressFamily && x.GetAddressBytes().AsSpan().SequenceEqual(y.GetAddressBytes());
    }
}
