namespace PacketWatch.Core.Wifi;

/// <summary>
/// Analyse des réseaux Wi-Fi à proximité via <c>wlanapi.dll</c> (§V2.4.2). Information uniquement : ne change jamais de réseau.
/// Ne lève jamais d'exception : toute indisponibilité passe par <see cref="WifiScanResult.Availability"/>.
/// </summary>
public interface IWifiScanner
{
    /// <param name="refresh"><c>true</c> (« Actualiser ») : <c>WlanScan</c> puis attente de la fin du balayage avant lecture.</param>
    /// <param name="cancellationToken">Annulation.</param>
    Task<WifiScanResult> ScanAsync(bool refresh, CancellationToken cancellationToken);
}

/// <summary>Lecture des éléments d'information bruts d'un BSS (RSN, WPA, WPS, HT/VHT/HE). Sans état, testable sur fixtures <c>.bin</c>.</summary>
public interface IWifiElementParser
{
    WifiElementInfo Parse(ReadOnlySpan<byte> informationElements, WifiBand band);
}

/// <summary>Conversion fréquence → bande/canal et calcul d'occupation des canaux (2,4 et 5 GHz). Sans état.</summary>
public interface IWifiChannelAnalyzer
{
    /// <summary>Bande et canal d'une fréquence centrale ; <see cref="WifiBand.Unknown"/> / 0 si hors plan.</summary>
    (WifiBand Band, int Channel) FromFrequency(int centerFrequencyMhz);

    IReadOnlyList<ChannelOccupancy> ComputeOccupancy(IReadOnlyList<WifiNetwork> networks);
}
