using MediaEngine.Domain.Entities;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Admin;

public static class TuvimaAdminApplication
{
    public static async Task<int> RunAsync(
        string[] args,
        CancellationToken ct = default)
    {
        var console = new SystemAdminConsole();
        if (!AdminCommandOptions.TryParse(args, out var options, out var error))
        {
            console.WriteError(error);
            WriteHelp(console);
            return 2;
        }

        if (options.ShowHelp)
        {
            WriteHelp(console);
            return 0;
        }

        var authorizer = new SystemHostRecoveryAuthorizer();
        try
        {
            // Authorize before resolving or probing the library path so an
            // unprivileged caller cannot use this tool to inspect host state.
            authorizer.EnsureAuthorized();
        }
        catch (UnauthorizedAccessException ex)
        {
            console.WriteError(ex.Message);
            return 3;
        }

        var configDirectory = options.ConfigDirectory
            ?? Environment.GetEnvironmentVariable("TUVIMA_CONFIG_DIR")
            ?? "config";
        var databasePath = TuvimaDataPathResolver.ResolveDatabasePath(
            configDirectory,
            Environment.GetEnvironmentVariable("TUVIMA_DB_PATH"),
            Environment.GetEnvironmentVariable("TUVIMA_LIBRARY_ROOT"));
        var fullDatabasePath = Path.GetFullPath(databasePath);
        if (!File.Exists(fullDatabasePath))
        {
            console.WriteError($"Library database was not found at '{fullDatabasePath}'. Use --config-dir or TUVIMA_DB_PATH to select the installed library.");
            return 4;
        }

        using var database = new DatabaseConnection(fullDatabasePath);
        var identities = new IdentityRepository(database);
        if (options.Command == AdminCommand.SetupCode)
        {
            var setupCommand = new SetupCodeCommand(
                authorizer,
                identities.IsAdministratorBootstrapCompletedAsync,
                new SetupCodeRepository(database),
                console,
                TimeProvider.System);
            return await setupCommand.ExecuteAsync(ct).ConfigureAwait(false);
        }

        var accounts = new AccountRepository(database);
        var profiles = new ProfileRepository(database);
        using var configuration = new ConfigurationDirectoryLoader(configDirectory);
        var identity = new FirstPartyIdentityService(
            identities,
            accounts,
            profiles,
            new PasswordHasher<AccountCredential>(),
            new PasswordHasher<ProfileCredential>(),
            TimeProvider.System,
            new ConfigurationAuthenticationPolicyProvider(configuration));
        if (options.Command == AdminCommand.ResetTwoStep)
        {
            return await new ResetTwoStepCommand(authorizer, identity, console)
                .ExecuteAsync(options.SignInName, ct).ConfigureAwait(false);
        }

        var command = new ResetAdministratorPasswordCommand(
            authorizer,
            identity,
            console);
        return await command.ExecuteAsync(options.SignInName, ct).ConfigureAwait(false);
    }

    internal static void WriteHelp(IAdminConsole console)
    {
        console.WriteLine("Library host administration");
        console.WriteLine(string.Empty);
        console.WriteLine("Usage:");
        console.WriteLine("  tuvima-admin auth reset-password [--name <sign-in name>] [--config-dir <path>]");
        console.WriteLine("  tuvima-admin auth reset-two-step [--name <sign-in name>] [--config-dir <path>]");
        console.WriteLine("  tuvima-admin setup code [--config-dir <path>]");
        console.WriteLine(string.Empty);
        console.WriteLine("Run these on the computer that hosts Library, as its administrator: an elevated terminal on Windows,");
        console.WriteLine("root (for example with sudo) on Linux or macOS, or 'docker exec -it <container> tuvima-admin ...' for the");
        console.WriteLine("container (-it is needed so the password can be typed).");
        console.WriteLine(string.Empty);
        console.WriteLine("'auth reset-password' is for an administrator who is locked out: forgot the password, lost the recovery");
        console.WriteLine("codes, or lost the passkey. Give the administrator's sign-in name with --name (case and spacing do not");
        console.WriteLine("matter). It asks for a new password twice without showing it, ends every session, lifts a sign-in lockout and");
        console.WriteLine("prints ten new one-time recovery codes; the old codes stop working. Other people are reset from");
        console.WriteLine("Settings > Security by an administrator, or with a recovery code on the sign-in page.");
        console.WriteLine(string.Empty);
        console.WriteLine("'auth reset-two-step' turns off two-step codes for someone who lost their authenticator app and");
        console.WriteLine("their recovery codes. They can turn the codes back on from Account > Security.");
        console.WriteLine(string.Empty);
        console.WriteLine("'setup code' prints a one-time code (valid 30 minutes) that lets you start first-run setup");
        console.WriteLine("from another device on your home network. It is refused once an administrator exists.");
        console.WriteLine(string.Empty);
        console.WriteLine("If the library is not found, point to it with --config-dir <path> or the TUVIMA_CONFIG_DIR / TUVIMA_DB_PATH");
        console.WriteLine("environment variables.");
    }

    internal enum AdminCommand
    {
        ResetPassword,
        ResetTwoStep,
        SetupCode,
    }

    internal sealed record AdminCommandOptions(
        bool ShowHelp,
        string? SignInName,
        string? ConfigDirectory,
        AdminCommand Command = AdminCommand.ResetPassword)
    {
        public static bool TryParse(
            IReadOnlyList<string> args,
            out AdminCommandOptions options,
            out string error)
        {
            options = new(false, null, null);
            error = string.Empty;
            if (args.Count == 1 && args[0] is "--help" or "-h")
            {
                options = options with { ShowHelp = true };
                return true;
            }

            var command = AdminCommand.ResetPassword;
            if (args.Count >= 2
                && args[0].Equals("setup", StringComparison.OrdinalIgnoreCase)
                && args[1].Equals("code", StringComparison.OrdinalIgnoreCase))
            {
                command = AdminCommand.SetupCode;
            }
            else if (args.Count >= 2
                && args[0].Equals("auth", StringComparison.OrdinalIgnoreCase)
                && args[1].Equals("reset-two-step", StringComparison.OrdinalIgnoreCase))
            {
                command = AdminCommand.ResetTwoStep;
            }
            else if (args.Count < 2
                || !args[0].Equals("auth", StringComparison.OrdinalIgnoreCase)
                || !args[1].Equals("reset-password", StringComparison.OrdinalIgnoreCase))
            {
                error = "Unknown command.";
                return false;
            }

            string? signInName = null;
            string? configDirectory = null;
            for (var index = 2; index < args.Count; index++)
            {
                if (args[index] is "--help" or "-h")
                {
                    options = new(true, signInName, configDirectory, command);
                    return true;
                }

                if (index + 1 >= args.Count)
                {
                    error = $"Option '{args[index]}' requires a value.";
                    return false;
                }

                var value = args[++index];
                if (args[index - 1].Equals("--name", StringComparison.OrdinalIgnoreCase))
                {
                    signInName = value;
                }
                else if (args[index - 1].Equals("--config-dir", StringComparison.OrdinalIgnoreCase))
                {
                    configDirectory = value;
                }
                else
                {
                    error = $"Unknown option '{args[index - 1]}'.";
                    return false;
                }
            }

            if (command == AdminCommand.SetupCode && signInName is not null)
            {
                error = "'setup code' does not take --name.";
                return false;
            }

            options = new(false, signInName, configDirectory, command);
            return true;
        }
    }
}
