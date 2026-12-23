using PacketWatch.Core.Discovery;

namespace PacketWatch.Core.Tests.Discovery;

public sealed class DeviceNameCluesTests
{
    [Theory]
    [InlineData("redmi-note-11-pro-5g.home", DeviceKind.Phone, "Redmi Note 11 Pro 5G")]
    [InlineData("Galaxy-S21-FE-de-Marie.lan", DeviceKind.Phone, "Galaxy S21 FE")]
    [InlineData("pixel-7", DeviceKind.Phone, "Pixel 7")]
    [InlineData("iPhone-de-Marie.home", DeviceKind.Phone, "iPhone")]
    [InlineData("Maries-iPhone", DeviceKind.Phone, "iPhone")]
    [InlineData("freebox-player-pop.home", DeviceKind.Television, "Freebox Player Pop")]
    [InlineData("freebox-player-2.home", DeviceKind.Television, "Freebox Player")]
    [InlineData("Apple-TV.local", DeviceKind.Television, "Apple TV")]
    [InlineData("PS5-123", DeviceKind.GameConsole, "PlayStation 5")]
    [InlineData("DESKTOP-4F7K2QA", DeviceKind.Computer, null)]
    [InlineData("BRW0080925A1B2C.home", DeviceKind.Printer, "Brother")]
    [InlineData("HP LaserJet Pro M404", DeviceKind.Printer, "HP LaserJet Pro M404")]
    [InlineData("android-3f2a.lan", DeviceKind.Phone, null)]
    [InlineData("android-tv-salon", DeviceKind.Television, null)]
    [InlineData("TV2", DeviceKind.Television, null)]
    [InlineData("marie-pc.home", DeviceKind.Computer, null)]
    [InlineData("srv-prod-01", DeviceKind.Computer, null)]
    [InlineData("nas01", DeviceKind.Nas, null)]
    [InlineData("imprimante-bureau", DeviceKind.Printer, null)]
    [InlineData("freebox-repeteur.home", DeviceKind.Router, null)]
    [InlineData("shellyplug-s-1a2b3c", DeviceKind.SmartHome, "Shelly")]
    public void Telling_names_give_a_kind_and_a_model(string host, DeviceKind kind, string? model) =>
        Assert.Equal(new DeviceIdentity(kind, null, model), DeviceNameClues.Identify(host));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("--")]
    [InlineData("galaxy-watch-6")]
    [InlineData("brnouvelleprise")]
    [InlineData("marie.home")]
    [InlineData("capacite-3")]
    [InlineData("box.redmi-note-11.fr")]      // seul le nom de la machine compte, pas son domaine
    public void Other_names_say_nothing(string? host) => Assert.Null(DeviceNameClues.Identify(host));
}
