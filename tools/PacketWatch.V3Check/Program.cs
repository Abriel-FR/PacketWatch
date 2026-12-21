// Lot 24 — sondage des API V3 (plan V3 §A1, §A3). Outil jetable, hors solution livrée, sans droits administrateur.
//
//   PacketWatch.V3Check icmp <cible> [--source <ip>] [--ttl n] [--count n] [--timeout ms] [--interval ms] [--raw]
//        ping natif Windows (IcmpSendEcho2Ex / Icmp6SendEcho2) avec adresse source imposée, comparé au Ping .NET
//   PacketWatch.V3Check cards
//        cartes actives : nom, type, état, vitesse, adresses, passerelle, DNS, DHCP, Wi-Fi + commandes icmp suggérées
//   PacketWatch.V3Check host [--seconds 600]
//        relevé chaque seconde : journal des seuls changements + instantané toutes les 60 s
//
// Chaque commande écrit aussi sa sortie dans out/<commande>_<détail>_<machine>_<date>.txt.

using System.Text;
using PacketWatch.V3Check;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0)
{
    return Usage();
}

var outDir = Output.LocateDirectory();
var rest = args[1..];

return args[0].ToLowerInvariant() switch
{
    "icmp" => await IcmpCommand.RunAsync(rest, outDir),
    "cards" => await CardsCommand.RunAsync(outDir),
    "host" => await HostCommand.RunAsync(rest, outDir),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("PacketWatch.V3Check icmp <cible> [--source <ip>] [--ttl n] [--count n] [--timeout ms] [--interval ms] [--raw]");
    Console.WriteLine("PacketWatch.V3Check cards");
    Console.WriteLine("PacketWatch.V3Check host [--seconds 600]");
    return 1;
}
