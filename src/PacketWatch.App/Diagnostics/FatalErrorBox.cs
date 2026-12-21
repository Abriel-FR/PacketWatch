using System.Runtime.InteropServices;

namespace PacketWatch.App.Diagnostics;

/// <summary>
/// Dernier recours quand l'interface Avalonia n'a pas pu démarrer (pilote graphique, session sans affichage…) :
/// boîte de message native sous Windows, sortie d'erreur ailleurs. Jamais de pile d'appels à l'écran (§7).
/// </summary>
internal static class FatalErrorBox
{
    private const uint MB_OK = 0x0;
    private const uint MB_ICONERROR = 0x10;
    private const uint MB_SETFOREGROUND = 0x10000;

    public static void Show(string message)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                _ = MessageBoxW(IntPtr.Zero, message, "PacketWatch", MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
            else
                Console.Error.WriteLine("PacketWatch : " + message);
        }
        catch (Exception)
        {
            // Rien de plus à tenter : le détail est déjà dans le journal.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
