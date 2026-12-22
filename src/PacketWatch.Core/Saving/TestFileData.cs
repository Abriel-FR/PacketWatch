using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using PacketWatch.Core.Classification;
using PacketWatch.Core.Host;
using PacketWatch.Core.NetworkPath;
using PacketWatch.Core.Probing;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Saving;

/// <summary>
/// Contenu d'un fichier de test, version 1. Les noms de ces propriétés, et ceux des types du Core qu'elles contiennent, sont le
/// format du fichier : un renommage rendrait illisibles les fichiers déjà enregistrés (vérifié par les tests).
/// </summary>
internal sealed record TestFileData(
    string Format,
    int Version,
    DateTimeOffset SavedAt,
    SessionOptions Options,
    SessionInfo Info,
    SampleColumns Pings,
    IReadOnlyList<SessionMarker> Markers,
    IReadOnlyList<PointData> Points,
    PathData? Path,
    HostData? Host);

/// <summary>Lu avant le reste : le contenu d'une version plus récente peut être différent.</summary>
internal sealed record TestFileHeader(string Format, int Version);

internal sealed record PointData(TestPointRole Role, IPAddress Address, ThresholdProfile Profile, int Hop, SampleColumns Samples);

internal sealed record PathData(PathSnapshot Snapshot, IReadOnlyList<HopData> Hops);

/// <param name="Number">Numéro du saut.</param>
/// <param name="Samples">Mesures par tour.</param>
/// <param name="Levels">Un chiffre par mesure : valeur de <see cref="SignalLevel"/>.</param>
/// <param name="Responders">Index du répondant ; -1 sans réponse.</param>
internal sealed record HopData(int Number, SampleColumns Samples, string Levels, int[] Responders);

internal sealed record HostData(string InterfaceId, HostSnapshot? Initial, HostSnapshot? Current, IReadOnlyList<HostEvent> Events);

/// <summary>Mesures rangées par colonnes : un test de plusieurs heures reste un petit fichier une fois compressé.</summary>
/// <param name="First">Première séquence (ou premier tour).</param>
/// <param name="Steps">Écart avec l'instant d'envoi précédent, en ms ; le premier part du démarrage du test.</param>
/// <param name="Rtts">Latences en ms.</param>
/// <param name="Statuses">Un chiffre par mesure : valeur de <see cref="ProbeStatus"/>.</param>
internal sealed record SampleColumns(int First, int[] Steps, int[] Rtts, string Statuses)
{
    public static SampleColumns From(int first, ReadOnlySpan<ProbeResult> samples)
    {
        var steps = new int[samples.Length];
        var rtts = new int[samples.Length];
        var statuses = new char[samples.Length];
        var previous = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            steps[i] = samples[i].OffsetMs - previous;
            previous = samples[i].OffsetMs;
            rtts[i] = samples[i].RttMs;
            statuses[i] = (char)('0' + (int)samples[i].Status);
        }

        return new SampleColumns(first, steps, rtts, new string(statuses));
    }

    /// <exception cref="InvalidDataException">Colonnes incohérentes.</exception>
    /// <exception cref="OverflowException">Valeur hors limites.</exception>
    public ProbeResult[] ToSamples()
    {
        if (First < 0 || Steps.Length != Statuses.Length || Rtts.Length != Statuses.Length)
        {
            throw new InvalidDataException("Colonnes de mesures incohérentes.");
        }

        var samples = new ProbeResult[Steps.Length];
        var offset = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            offset = checked(offset + Steps[i]);
            var status = (ProbeStatus)checked((byte)(Statuses[i] - '0'));
            if (offset < 0 || !Enum.IsDefined(status))
            {
                throw new InvalidDataException("Mesure invalide.");
            }

            samples[i] = new ProbeResult(checked(First + i), offset, checked((ushort)Rtts[i]), status);
        }

        return samples;
    }
}

internal static class TestFileJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IgnoreReadOnlyProperties = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(), new AddressConverter() },
    };

    private sealed class AddressConverter : JsonConverter<IPAddress>
    {
        public override IPAddress Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            IPAddress.TryParse(reader.GetString(), out var address) ? address : throw new JsonException("Adresse IP invalide.");

        public override void Write(Utf8JsonWriter writer, IPAddress value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
