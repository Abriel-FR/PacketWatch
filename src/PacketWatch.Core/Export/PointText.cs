using PacketWatch.Core.Localization;
using PacketWatch.Core.Session;

namespace PacketWatch.Core.Export;

/// <summary>Noms des points interrogés avec la destination, communs à la grille, à la route et au rapport.</summary>
public static class PointText
{
    public static string Destination => "Destination";

    public static string Name(TestPointRole role) => role switch
    {
        TestPointRole.Gateway => Lang.T("Box", "Router"),
        TestPointRole.Operator => Lang.T("Opérateur", "Provider"),
        _ => "Internet",
    };
}
