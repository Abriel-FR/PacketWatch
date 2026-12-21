using System.Runtime.InteropServices;
using System.Text;

namespace PacketWatch.Prototype;

/// <summary>Codes SGR utilisés par le prototype.</summary>
internal static class Ansi
{
    public const string Good = "32";
    public const string Medium = "33";
    public const string Bad = "91";
    public const string Lost = "97;41";
    public const string Dim = "90";
    public const string Bold = "1";
    public const string Warning = "93";
    public const string Marker = "36";
    public const string Error = "91";
    public const string BadgeUnknown = "30;47";
    public const string BadgeStable = "30;42";
    public const string BadgeMinor = "30;43";
    public const string BadgeMajor = "97;41";
    public const string BadgeOutage = "97;100";
}

/// <summary>
/// Accès console : séquences VT (couleurs, zone « en direct » redessinée) si disponibles,
/// sinon mode texte simple (sortie redirigée, <c>--plain</c>, terminal sans VT).
/// </summary>
internal static class Terminal
{
    /// <summary>Séquences VT actives : couleurs et zone en direct.</summary>
    public static bool Vt { get; private set; }

    /// <summary>Couleurs actives (VT et pas de <c>NO_COLOR</c>).</summary>
    public static bool Color { get; private set; }

    public static bool CanReadKeys => !Console.IsInputRedirected;

    private static bool _cursorHidden;

    public static void Init(bool plain)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { /* console sans encodage modifiable */ }

        Vt = !plain && !Console.IsOutputRedirected && TryEnableVt();
        Color = Vt && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Restore();
    }

    public static string Paint(string text, string code) => Color ? $"\x1b[{code}m{text}\x1b[0m" : text;

    public static void Write(string text)
    {
        Console.Out.Write(text);
        Console.Out.Flush();
    }

    public static void WriteLine(string text = "") => Write(text + "\n");

    public static void HideCursor()
    {
        if (!Vt || _cursorHidden) return;
        _cursorHidden = true;
        Write("\x1b[?25l");
    }

    public static void ShowCursor()
    {
        if (!_cursorHidden) return;
        _cursorHidden = false;
        Write("\x1b[?25h");
    }

    public static void Restore()
    {
        try { ShowCursor(); } catch { /* sortie fermée */ }
    }

    /// <summary>Largeur utile de la console (80 par défaut).</summary>
    public static int Width
    {
        get
        {
            try { return Console.WindowWidth > 0 ? Console.WindowWidth : 80; }
            catch { return 80; }
        }
    }

    private static bool TryEnableVt()
    {
        if (!OperatingSystem.IsWindows())
            return !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.Ordinal);

        try
        {
            var handle = GetStdHandle(StdOutputHandle);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
            if (!GetConsoleMode(handle, out uint mode)) return false;
            if ((mode & EnableVirtualTerminalProcessing) != 0) return true;
            return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }
        catch
        {
            return false;
        }
    }

    private const int StdOutputHandle = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}
