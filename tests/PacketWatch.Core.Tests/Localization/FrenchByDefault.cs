using System.Runtime.CompilerServices;
using PacketWatch.Core.Localization;

namespace PacketWatch.Core.Tests.Localization;

/// <summary>
/// L'application démarre en anglais, mais les tests vérifient les textes français, sauf dans un <c>Lang.Scope</c>.
/// </summary>
internal static class FrenchByDefault
{
    [ModuleInitializer]
    internal static void Initialize() => Lang.Use(UiLanguage.French);
}
