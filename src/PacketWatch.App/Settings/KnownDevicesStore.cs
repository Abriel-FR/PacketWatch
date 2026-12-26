using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Text.Json.Serialization;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Discovery;
using PacketWatch.Core.Export;
using PacketWatch.Core.Nearby;

namespace PacketWatch.App.Settings;

/// <summary>Un appareil déjà vu : de quoi le reconnaître et le tester à nouveau.</summary>
public sealed record KnownDevice
{
    /// <summary>Réseau où il a été vu : adresse MAC de la box.</summary>
    public string Network { get; init; } = "";

    public string Address { get; init; } = "";

    /// <summary><c>null</c> si l'appareil s'est présenté sans figurer dans la table des voisins.</summary>
    public string? Mac { get; init; }

    public string? HostName { get; init; }
    public string? Vendor { get; init; }

    /// <summary>Type, nom et modèle annoncés par l'appareil.</summary>
    public DeviceKind Kind { get; init; }
    public string? DeviceName { get; init; }
    public string? Model { get; init; }

    public DateTimeOffset LastSeen { get; init; }

    /// <summary>L'adresse MAC désigne l'appareil ; sans elle, il faut la même adresse IP et le même nom annoncé.</summary>
    internal bool IsSameDevice(KnownDevice other) => Network == other.Network
        && (Mac is not null && other.Mac is not null
            ? Mac == other.Mac
            : Address == other.Address && DeviceName == other.DeviceName);

    internal static KnownDevice From(NearbyTarget target, string network, DateTimeOffset lastSeen) => new()
    {
        Network = network,
        Address = target.Address.ToString(),
        Mac = target.Mac is null ? null : NearbyText.Mac(target.Mac),
        HostName = target.HostName,
        Vendor = target.Vendor.Vendor,
        Kind = target.Device?.Kind ?? DeviceKind.Unknown,
        DeviceName = target.Device?.Name,
        Model = target.Device?.Model,
        LastSeen = lastSeen,
    };

    /// <summary>Ligne de l'accueil ; <c>null</c> si le fichier contient une adresse illisible.</summary>
    internal NearbyTarget? ToTarget(DateTimeOffset now)
    {
        PhysicalAddress? mac = null;
        if (!IPAddress.TryParse(Address, out var address) || (Mac is not null && !PhysicalAddress.TryParse(Mac, out mac))) return null;
        var isAnnounced = Kind != DeviceKind.Unknown || DeviceName is not null || Model is not null;
        return new NearbyTarget(address, TargetRoles.Neighbor, HostName, mac, new MacVendor(Vendor, KnownDevices.IsRandom(mac)),
            now - LastSeen, SignalClassifier.Instance.SelectProfile(address))
        {
            Device = isAnnounced ? new DeviceIdentity(Kind, DeviceName, Model) : null,
        };
    }
}

/// <summary>Rapproche un relevé et les appareils déjà vus sur le même réseau.</summary>
internal static class KnownDevices
{
    /// <summary>Adresse MAC de la box ; <c>null</c> si elle est inconnue : rien n'est alors retenu ni rappelé.</summary>
    public static string? Network(NearbyTargetsSnapshot snapshot) =>
        snapshot.Targets.FirstOrDefault(t => t.Roles.HasFlag(TargetRoles.Gateway) && t.Mac is not null)?.Mac is { } mac ? NearbyText.Mac(mac) : null;

    /// <summary>Voisins du relevé, à retenir. La box et les serveurs viennent de la configuration réseau : inutile.</summary>
    /// <param name="snapshot">Relevé affiché.</param>
    /// <param name="announced">Adresses des appareils qui viennent de se présenter.</param>
    public static IReadOnlyList<KnownDevice> Seen(NearbyTargetsSnapshot snapshot, IReadOnlyList<IPAddress> announced)
    {
        if (Network(snapshot) is not { } network) return [];
        return [.. snapshot.Targets.Where(t => t.Roles == TargetRoles.Neighbor).Select(t => KnownDevice.From(t, network,
            announced.Contains(t.Address) ? DateTimeOffset.Now : snapshot.CapturedAt - (t.LastSeenAgo ?? TimeSpan.Zero)))];
    }

    /// <summary>Appareils déjà vus sur ce réseau et absents du relevé, du plus récent au plus ancien.</summary>
    public static IReadOnlyList<NearbyTarget> Missing(NearbyTargetsSnapshot snapshot, IReadOnlyList<KnownDevice> known, DateTimeOffset now)
    {
        var network = Network(snapshot);
        var missing = new List<NearbyTarget>();
        if (network is null) return missing;
        foreach (var target in known.Where(k => k.Network == network).OrderByDescending(k => k.LastSeen).Select(k => k.ToTarget(now)).OfType<NearbyTarget>())
        {
            if (!snapshot.Targets.Concat(missing).Any(t => Replaces(t, target))) missing.Add(target);
        }

        return missing;
    }

    /// <summary>
    /// Même carte, ou adresse IP reprise par un autre appareil : la tester ne testerait plus celui-ci. Un téléphone qui change
    /// d'adresse MAC aléatoire est reconnu à son nom.
    /// </summary>
    private static bool Replaces(NearbyTarget current, NearbyTarget known) =>
        (known.Mac is not null && known.Mac.Equals(current.Mac))
        || known.Address.Equals(current.Address)
        || ((known.Mac is null || IsRandom(known.Mac)) && NearbyText.Name(known) is { } name
            && string.Equals(name, NearbyText.Name(current), StringComparison.OrdinalIgnoreCase));

    /// <summary>Adresse MAC choisie par l'appareil, et non par son fabricant.</summary>
    public static bool IsRandom(PhysicalAddress? mac) => mac?.GetAddressBytes() is [var first, ..] && (first & 0x02) != 0;
}

/// <summary>
/// Appareils déjà vus : <c>known-devices.json</c>, à côté des réglages mais à part, parce qu'il contient des adresses. Il ne quitte
/// pas ce poste, et « Les oublier » supprime le fichier. Ne lève jamais d'exception : sans fichier lisible, la liste est vide.
/// </summary>
public sealed class KnownDevicesStore
{
    public const int MaxDevices = 200;

    /// <summary>Au-delà, l'appareil est oublié : un invité ne reste pas dans la liste.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    private readonly string? _path;
    private IReadOnlyList<KnownDevice> _memory = [];   // seule copie sans dossier

    /// <param name="folder">Dossier du fichier ; <c>null</c> = liste gardée en mémoire seulement.</param>
    public KnownDevicesStore(string? folder) => _path = folder is null ? null : Path.Combine(folder, "known-devices.json");

    public string? FilePath => _path;

    public IReadOnlyList<KnownDevice> Load()
    {
        if (_path is null) return Recent(_memory);
        try
        {
            if (!File.Exists(_path)) return [];
            var read = JsonSerializer.Deserialize(File.ReadAllText(_path), KnownDevicesJsonContext.Default.ListKnownDevice);
            return Recent((read ?? []).Where(d => !string.IsNullOrEmpty(d?.Network) && !string.IsNullOrEmpty(d.Address)));
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : appareils déjà vus illisibles : {0}", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Ajoute les appareils, ou les met à jour, et rend la nouvelle liste. Le fichier est relu d'abord : une autre fenêtre a pu y
    /// écrire. Un nom ou un modèle déjà connu n'est pas perdu quand l'appareil se tait.
    /// </summary>
    public IReadOnlyList<KnownDevice> Add(IReadOnlyList<KnownDevice> devices)
    {
        var list = Load().ToList();
        if (devices.Count == 0) return list;
        foreach (var device in devices)
        {
            var merged = device;
            if (list.Find(d => d.IsSameDevice(device)) is { } old)
            {
                var isSilent = device is { Kind: DeviceKind.Unknown, DeviceName: null, Model: null };
                merged = device with
                {
                    // L'adresse IPv4 reste valable ; une adresse IPv6 locale dépend de la carte de ce poste.
                    Address = device.Address.Contains(':') && !old.Address.Contains(':') ? old.Address : device.Address,
                    Mac = device.Mac ?? old.Mac,
                    Vendor = device.Mac is null ? old.Vendor : device.Vendor,
                    HostName = device.HostName ?? old.HostName,
                    Kind = isSilent ? old.Kind : device.Kind,
                    DeviceName = isSilent ? old.DeviceName : device.DeviceName,
                    Model = isSilent ? old.Model : device.Model,
                    LastSeen = device.LastSeen > old.LastSeen ? device.LastSeen : old.LastSeen,
                };
                list.RemoveAll(d => d.IsSameDevice(device));
            }

            list.Add(merged);
        }

        var kept = Recent(list);
        Write(kept);
        return kept;
    }

    public void Clear()
    {
        _memory = [];
        if (_path is null) return;
        try { File.Delete(_path); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { Trace.TraceWarning("PacketWatch : appareils déjà vus non effacés : {0}", ex.Message); }
    }

    private static IReadOnlyList<KnownDevice> Recent(IEnumerable<KnownDevice> devices)
    {
        var oldest = DateTimeOffset.Now - MaxAge;
        return [.. devices.Where(d => d.LastSeen >= oldest).OrderByDescending(d => d.LastSeen).Take(MaxDevices)];
    }

    private void Write(IReadOnlyList<KnownDevice> devices)
    {
        _memory = devices;
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = $"{_path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize([.. devices], KnownDevicesJsonContext.Default.ListKnownDevice));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("PacketWatch : appareils déjà vus non enregistrés : {0}", ex.Message);
        }
    }
}

/// <summary>Lecture et écriture JSON sans réflexion.</summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<KnownDevice>))]
internal sealed partial class KnownDevicesJsonContext : JsonSerializerContext;
