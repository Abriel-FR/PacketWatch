// Lot 11 — sondage des API V2 (dossier V2 §V2.2.1, §V2.4, §V2.7). Outil jetable, hors solution livrée.
//
//   PacketWatch.V2Check ttl <destination> [-4|-6]   ping à TTL 1 à 30 (découverte ×3 puis 5 tours de suivi)
//   PacketWatch.V2Check neighbors                   interface routée, passerelles, DNS, DHCP, table des voisins
//   PacketWatch.V2Check wifi [--no-scan]            interfaces, réseau connecté, points d'accès, localisation, service
//
// Chaque commande écrit aussi sa sortie dans out/<commande>_<machine>_<date>.txt ;
// « wifi » range les éléments d'information bruts (.bin) et un index.json dans out/<même nom>/.

using System.Text;
using PacketWatch.V2Check;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0)
{
    return Usage();
}

var outDir = Output.LocateDirectory();
var rest = args[1..];

return args[0].ToLowerInvariant() switch
{
    "ttl" => await TtlCommand.RunAsync(rest, outDir),
    "neighbors" => await NeighborsCommand.RunAsync(outDir),
    "wifi" => await WifiCommand.RunAsync(rest, outDir),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("PacketWatch.V2Check ttl <destination> [-4|-6]");
    Console.WriteLine("PacketWatch.V2Check neighbors");
    Console.WriteLine("PacketWatch.V2Check wifi [--no-scan]");
    return 1;
}
