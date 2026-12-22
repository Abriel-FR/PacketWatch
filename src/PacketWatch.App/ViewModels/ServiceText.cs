using PacketWatch.Core.Export;
using PacketWatch.Core.Localization;
using PacketWatch.Core.Service;

namespace PacketWatch.App.ViewModels;

/// <summary>Textes de l'onglet « Tester un service » : état de chaque étape, conclusion et piste.</summary>
internal static class ServiceText
{
    public static string StepName(ServiceStep step) => step switch
    {
        ServiceStep.Dns => "DNS",
        ServiceStep.Ping => "Ping",
        ServiceStep.Port => "Port",
        _ => "HTTPS",
    };

    /// <summary>Question à laquelle répond l'étape.</summary>
    public static string StepQuestion(ServiceStep step) => step switch
    {
        ServiceStep.Dns => Lang.T("Le nom est-il connu ?", "Is the name known?"),
        ServiceStep.Ping => Lang.T("La machine répond-elle ?", "Does the machine reply?"),
        ServiceStep.Port => Lang.T("Le service accepte-t-il la connexion ?", "Does the service accept the connection?"),
        _ => Lang.T("Le site répond-il de façon sécurisée ?", "Does the website reply securely?"),
    };

    public static string InputError(ServiceInputError error) => error switch
    {
        ServiceInputError.Empty => Lang.T("Saisissez l'adresse du service : nom, IP ou adresse https://.",
            "Enter the address of the service: name, IP or https:// address."),
        ServiceInputError.InvalidPort => Lang.T("Port invalide : un nombre de 1 à 65535.", "Invalid port: a number from 1 to 65535."),
        _ => Lang.T("Adresse invalide : un nom, une IP ou une adresse https://.", "Invalid address: a name, an IP or an https:// address."),
    };

    /// <summary>Durée d'une étape : « 24 ms », « &lt; 1 ms », vide si elle n'a pas été mesurée.</summary>
    public static string Elapsed(ServiceStepResult result) => result.ElapsedMs switch
    {
        null => "",
        < 1 => "< 1 ms",
        { } ms => DisplayFormat.Count((long)Math.Round(ms)) + " ms",
    };

    /// <summary>Ce que l'étape a constaté.</summary>
    public static string Detail(ServiceStepResult result, int port) => result.Status switch
    {
        ServiceStepStatus.NotRun => Lang.T("non testé", "not tested"),
        ServiceStepStatus.Running => Lang.T("en cours…", "in progress…"),
        ServiceStepStatus.Ok => result.Step switch
        {
            ServiceStep.Dns => Lang.T($"adresse trouvée : {result.Address}", $"address found: {result.Address}"),
            ServiceStep.Ping => Lang.T("la machine répond", "the machine replies"),
            ServiceStep.Port => Lang.T($"port {port} ouvert", $"port {port} open"),
            _ => HttpReply(result),
        },
        _ => Issue(result, port),
    };

    private static string HttpReply(ServiceStepResult result)
    {
        var reply = Lang.T($"le site répond (code {result.HttpStatus})", $"the website replies (code {result.HttpStatus})");
        return result.CertificateExpires is { } end
            ? reply + Lang.T($" · certificat valide jusqu'au {Date(end)}", $" · certificate valid until {Date(end)}")
            : reply;
    }

    private static string Date(DateTimeOffset date) => date.ToString(ReportFormat.DatePattern, Lang.Culture);

    private static string Issue(ServiceStepResult result, int port) => result.Issue switch
    {
        ServiceIssue.AddressEntered => Lang.T("adresse IP saisie, aucun nom à chercher", "IP address entered, no name to look up"),
        ServiceIssue.NameNotFound => Lang.T("nom inconnu", "unknown name"),
        ServiceIssue.NoAddressForFamily => Lang.T("aucune adresse de la famille demandée (option -4 ou -6)",
            "no address of the requested family (option -4 or -6)"),
        ServiceIssue.DnsTimeout => Lang.T("le serveur DNS ne répond pas", "the DNS server does not reply"),
        ServiceIssue.DnsFailed => Lang.T("la recherche du nom a échoué", "the name lookup failed"),
        ServiceIssue.NoPingReply => Lang.T("pas de réponse au ping", "no reply to ping"),
        ServiceIssue.PortRefused => Lang.T($"port {port} fermé : connexion refusée", $"port {port} closed: connection refused"),
        ServiceIssue.PortTimeout => Lang.T($"port {port} : aucune réponse", $"port {port}: no reply"),
        ServiceIssue.Unreachable => Lang.T("machine injoignable", "machine unreachable"),
        ServiceIssue.BlockedLocally => Lang.T("connexion interdite par ce poste", "connection blocked by this computer"),
        ServiceIssue.ConnectionFailed => Lang.T("la connexion a échoué", "the connection failed"),
        ServiceIssue.NotHttps => Lang.T($"sans objet pour le port {port}", $"not applicable to port {port}"),
        ServiceIssue.CertificateExpired => result.CertificateExpires is { } end
            ? Lang.T($"certificat expiré depuis le {Date(end)}", $"certificate expired on {Date(end)}")
            : Lang.T("certificat expiré", "certificate expired"),
        ServiceIssue.CertificateNotYetValid => Lang.T("certificat pas encore valide", "certificate not valid yet"),
        ServiceIssue.CertificateNameMismatch => Lang.T("certificat établi pour un autre nom", "certificate issued for another name"),
        ServiceIssue.CertificateUntrusted => Lang.T("certificat non reconnu par ce poste", "certificate not trusted by this computer"),
        ServiceIssue.TlsFailed => Lang.T("la connexion sécurisée n'a pas pu s'établir", "the secure connection could not be established"),
        ServiceIssue.HttpsTimeout => Lang.T("le site ne répond pas à temps", "the website does not reply in time"),
        ServiceIssue.NoHttpReply => Lang.T("connexion coupée avant la réponse du site", "connection closed before the website replied"),
        ServiceIssue.ServerError => Lang.T($"le serveur répond par une erreur (code {result.HttpStatus})",
            $"the server replies with an error (code {result.HttpStatus})"),
        _ => "",
    };

    /// <summary>« Bloqué à l'étape Port · … » ou « Le service répond ».</summary>
    public static string Verdict(ServiceReport report) => report.Blocking is { } blocking
        ? Lang.T($"Bloqué à l'étape {StepName(blocking.Step)} · {Detail(blocking, report.Target.Port)}",
            $"Blocked at the {StepName(blocking.Step)} step · {Detail(blocking, report.Target.Port)}")
        : Lang.T($"Le service {report.Target.Label} répond", $"The service {report.Target.Label} replies");

    /// <summary>Piste à suivre après la conclusion.</summary>
    public static string Advice(ServiceReport report)
    {
        var pinged = report[ServiceStep.Ping].Status == ServiceStepStatus.Ok;
        if (report.Blocking is not { } blocking)
        {
            return pinged
                ? Lang.T("Si l'application ne marche toujours pas, cherchez du côté de l'application ou du compte utilisé.",
                    "If the application still does not work, look at the application itself or the account used.")
                : Lang.T("Le ping reste sans réponse, mais ce n'est pas un problème : beaucoup de serveurs ignorent les pings.",
                    "The ping gets no reply, but this is not a problem: many servers ignore pings.");
        }

        return blocking.Issue switch
        {
            ServiceIssue.NameNotFound => Lang.T("Vérifiez l'orthographe. Pour un nom interne, vérifiez que le poste est sur le réseau de l'entreprise ou que le VPN est actif.",
                "Check the spelling. For an internal name, check that the computer is on the company network or that the VPN is active."),
            ServiceIssue.NoAddressForFamily => Lang.T("Relancez PacketWatch sans l'option -4 ou -6.", "Restart PacketWatch without the -4 or -6 option."),
            ServiceIssue.DnsTimeout or ServiceIssue.DnsFailed => Lang.T("Testez une adresse IP, 8.8.8.8 par exemple : si elle répond, le serveur DNS du poste est en cause ; sinon, c'est la connexion.",
                "Test an IP address such as 8.8.8.8: if it replies, the computer's DNS server is the cause; otherwise, it is the connection."),
            ServiceIssue.PortRefused => Lang.T("Une machine a répondu, mais rien n'accepte la connexion sur ce port : service arrêté, mauvais port, ou pare-feu qui refuse.",
                "A machine replied, but nothing accepts the connection on this port: service stopped, wrong port, or a firewall that refuses."),
            ServiceIssue.PortTimeout => pinged
                ? Lang.T("La machine répond au ping mais pas sur ce port : un pare-feu bloque probablement la connexion.",
                    "The machine replies to ping but not on this port: a firewall is probably blocking the connection.")
                : Lang.T("Ni le ping ni le port ne répondent : machine éteinte, adresse erronée, ou pare-feu entre les deux.",
                    "Neither the ping nor the port replies: machine turned off, wrong address, or a firewall in between."),
            ServiceIssue.Unreachable => Lang.T("Aucun chemin vers cette adresse : vérifiez la connexion du poste et le VPN si le service est interne.",
                "No path to this address: check the computer's connection, and the VPN if the service is internal."),
            ServiceIssue.BlockedLocally => Lang.T("Le pare-feu ou l'antivirus de ce poste empêche PacketWatch de se connecter.",
                "The firewall or antivirus of this computer prevents PacketWatch from connecting."),
            ServiceIssue.CertificateExpired or ServiceIssue.CertificateNotYetValid => Lang.T("Vérifiez d'abord la date et l'heure du poste. Si elles sont justes, le certificat est à renouveler sur le serveur.",
                "First check the date and time of the computer. If they are right, the certificate must be renewed on the server."),
            ServiceIssue.CertificateNameMismatch => Lang.T("Utilisez le nom exact du site, pas son adresse IP ni un raccourci. Sinon, le certificat du serveur est à corriger.",
                "Use the exact name of the website, not its IP address or an alias. Otherwise, the server's certificate must be fixed."),
            ServiceIssue.CertificateUntrusted => Lang.T("Certificat interne ou auto-signé, ou connexion inspectée par un pare-feu : l'autorité qui l'a émis n'est pas installée sur ce poste.",
                "Internal or self-signed certificate, or a connection inspected by a firewall: the authority that issued it is not installed on this computer."),
            ServiceIssue.TlsFailed => Lang.T("Ce port n'est peut-être pas en HTTPS, ou le serveur n'accepte pas les versions de sécurité de ce poste.",
                "This port may not use HTTPS, or the server does not accept the security versions of this computer."),
            ServiceIssue.HttpsTimeout or ServiceIssue.NoHttpReply => Lang.T("Le port est ouvert, mais le site derrière ne répond pas : serveur surchargé ou en panne, ou connexion coupée en route.",
                "The port is open, but the website behind it does not reply: server overloaded or down, or connection cut along the way."),
            ServiceIssue.ServerError => Lang.T("Le réseau n'est pas en cause : c'est à l'équipe qui gère le site de regarder.",
                "The network is not the cause: the team in charge of the website should look into it."),
            _ => Lang.T("Relancez le test. Si l'échec se répète, testez la destination dans un onglet « Nouveau test ».",
                "Run the test again. If it keeps failing, test the destination in a “New test” tab."),
        };
    }
}
