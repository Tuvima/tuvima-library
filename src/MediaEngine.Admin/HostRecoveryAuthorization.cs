using System.Runtime.InteropServices;
using System.Security.Principal;

namespace MediaEngine.Admin;

public interface IHostRecoveryAuthorizer
{
    void EnsureAuthorized();
}

public interface IHostPrivilegeProbe
{
    bool HasAdministrativeHostAccess();
}

public sealed class SystemHostRecoveryAuthorizer(
    IHostPrivilegeProbe privilegeProbe) : IHostRecoveryAuthorizer
{
    public SystemHostRecoveryAuthorizer()
        : this(new SystemHostPrivilegeProbe())
    {
    }

    public void EnsureAuthorized()
    {
        if (!privilegeProbe.HasAdministrativeHostAccess())
        {
            throw new UnauthorizedAccessException(
                "This command must run on the computer that hosts Library, as its administrator: an elevated terminal on Windows, root (for example with sudo) on Linux or macOS, "
                + "or inside the container with 'docker exec -it <container> tuvima-admin ...'. Nothing was changed.");
        }
    }
}

public sealed class SystemHostPrivilegeProbe : IHostPrivilegeProbe
{
    public bool HasAdministrativeHostAccess()
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        try
        {
            return GetEffectiveUserId() == 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
