using System.Net;
using PacketWatch.Core.Probing;

namespace PacketWatch.Core.Service;

/// <summary>Étapes du test d'un service, dans l'ordre.</summary>
public enum ServiceStep
{
    Dns,
    Ping,
    Port,
    Https,
}

/// <summary>État d'une étape.</summary>
public enum ServiceStepStatus
{
    /// <summary>Pas faite : une étape précédente bloque, ou le test a été arrêté.</summary>
    NotRun,
    Running,
    Ok,
    /// <summary>Anomalie qui n'empêche pas forcément le service de fonctionner (ping sans réponse).</summary>
    Warning,
    /// <summary>Étape qui bloque : les suivantes ne sont pas faites.</summary>
    Failed,
    /// <summary>Sans objet pour ce service.</summary>
    Skipped,
}

/// <summary>Précision sur l'état d'une étape, traduite en texte par l'interface.</summary>
public enum ServiceIssue
{
    None,

    /// <summary>DNS : adresse IP saisie, rien à résoudre.</summary>
    AddressEntered,
    NameNotFound,
    NoAddressForFamily,
    DnsFailed,
    DnsTimeout,

    NoPingReply,

    /// <summary>Port : la machine répond, mais refuse la connexion.</summary>
    PortRefused,
    /// <summary>Port : aucune réponse dans le délai.</summary>
    PortTimeout,
    /// <summary>Port : pas de route, ou hôte injoignable.</summary>
    Unreachable,
    /// <summary>Port : connexion interdite par le poste lui-même.</summary>
    BlockedLocally,
    ConnectionFailed,

    /// <summary>HTTPS : port d'un autre type de service.</summary>
    NotHttps,
    CertificateExpired,
    CertificateNotYetValid,
    CertificateNameMismatch,
    CertificateUntrusted,
    /// <summary>HTTPS : pas de connexion sécurisée (le port n'est peut-être pas en HTTPS).</summary>
    TlsFailed,
    HttpsTimeout,
    NoHttpReply,
    /// <summary>HTTPS : le serveur répond par une erreur 5xx.</summary>
    ServerError,
}

/// <summary>Conditions d'un test de service.</summary>
public sealed record ServiceTestOptions
{
    /// <summary><c>-4</c> / <c>-6</c>.</summary>
    public AddressFamilyPreference Family { get; init; } = AddressFamilyPreference.Any;

    public int PingTimeoutMs { get; init; } = ProbeOptions.DefaultTimeoutMs;

    /// <summary>
    /// Adresse déjà retenue par le test en cours : utilisée pour le ping, le port et HTTPS, même si le DNS en donne une autre
    /// (noms à plusieurs adresses). <c>null</c> = celle du DNS.
    /// </summary>
    public IPAddress? Address { get; init; }

    /// <summary>Adresse de la carte imposée ; <c>null</c> = choix du système.</summary>
    public IPAddress? Source { get; init; }
}

/// <summary>Résultat d'une étape.</summary>
public sealed record ServiceStepResult(ServiceStep Step, ServiceStepStatus Status, ServiceIssue Issue = ServiceIssue.None)
{
    /// <summary>Durée de l'étape ; latence de la réponse pour le ping.</summary>
    public double? ElapsedMs { get; init; }

    /// <summary>DNS : adresse trouvée, utilisée par les étapes suivantes.</summary>
    public IPAddress? Address { get; init; }

    /// <summary>HTTPS : code de la réponse.</summary>
    public int? HttpStatus { get; init; }

    /// <summary>HTTPS : fin de validité du certificat présenté.</summary>
    public DateTimeOffset? CertificateExpires { get; init; }
}

/// <summary>Bilan d'un test : une ligne par étape, dans l'ordre.</summary>
public sealed record ServiceReport(ServiceTarget Target, IReadOnlyList<ServiceStepResult> Steps)
{
    /// <summary>Étape qui bloque ; <c>null</c> si le service répond.</summary>
    public ServiceStepResult? Blocking => Steps.FirstOrDefault(s => s.Status == ServiceStepStatus.Failed);

    public ServiceStepResult this[ServiceStep step] => Steps[(int)step];
}
