using System.ComponentModel;
using System.Diagnostics;

namespace PacketWatch.Core.Service;

/// <summary>Issue de la demande d'autorisation.</summary>
public enum PermissionResult
{
    Granted,

    /// <summary>L'accord administrateur a été refusé : rien n'a changé.</summary>
    Declined,

    Failed,
}

/// <summary>Règle du pare-feu Windows qui laisse entrer les réponses des routeurs, nécessaire pour situer un blocage.</summary>
public interface IRouterReplyPermission
{
    /// <summary>La règle de PacketWatch existe déjà.</summary>
    Task<bool> IsGrantedAsync(CancellationToken cancellationToken);

    /// <summary>Ajoute la règle ; Windows demande l'accord d'un administrateur.</summary>
    Task<PermissionResult> RequestAsync();
}

/// <summary>
/// Règle entrante limitée à deux messages ICMP d'IPv4 : 11 (durée de vie épuisée) et 3 (destination injoignable). Aucun port ouvert.
/// Une règle limitée au programme ne suffit pas : Windows ne rattache pas ces messages à PacketWatch.
/// </summary>
/// <remarks>En IPv6, les règles d'origine de Windows laissent déjà entrer ces messages.</remarks>
public sealed class RouterReplyPermission : IRouterReplyPermission
{
    /// <summary>Nom de la règle, le même dans toutes les langues : il sert à la retrouver.</summary>
    public const string RuleName = "PacketWatch - router replies (ICMPv4)";

    private const int UacDeclined = 1223;   // ERROR_CANCELLED

    private static string SystemFile(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), name);

    public async Task<bool> IsGrantedAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(SystemFile("netsh.exe"), $"advfirewall firewall show rule name=\"{RuleName}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
            if (process is null) return false;
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0;   // 1 : aucune règle de ce nom
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("PacketWatch : règle du pare-feu : {0}", ex.Message);
            return false;
        }
    }

    /// <summary>Hors du thread de l'interface : Windows attend la réponse de l'utilisateur.</summary>
    public Task<PermissionResult> RequestAsync() => Task.Run(AddRuleAsync);

    private static async Task<PermissionResult> AddRuleAsync()
    {
        if (!OperatingSystem.IsWindows()) return PermissionResult.Failed;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(SystemFile("cmd.exe"), Arguments)
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (process is null) return PermissionResult.Failed;
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0 ? PermissionResult.Granted : PermissionResult.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == UacDeclined)
        {
            return PermissionResult.Declined;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("PacketWatch : règle du pare-feu : {0}", ex.Message);
            return PermissionResult.Failed;
        }
    }

    /// <summary>netsh n'accepte qu'un type ICMP par règle : deux règles du même nom, sans doublon si elles existaient.</summary>
    internal static string Arguments
    {
        get
        {
            var netsh = $"\"{SystemFile("netsh.exe")}\" advfirewall firewall";
            string Add(int type) => $"{netsh} add rule name=\"{RuleName}\" dir=in action=allow protocol=icmpv4:{type},any";
            return $"/d /s /c \"{netsh} delete rule name=\"{RuleName}\" & {Add(11)} && {Add(3)}\"";
        }
    }
}
