using MediaEngine.Identity.Contracts;

namespace MediaEngine.Admin.Tests;

public sealed class ResetAdministratorPasswordCommandTests
{
    [Fact]
    public void HostAuthorizer_AllowsAnElevatedOperatingSystemPrincipal()
    {
        var authorizer = new SystemHostRecoveryAuthorizer(new FixedPrivilegeProbe(true));

        authorizer.EnsureAuthorized();
    }

    [Fact]
    public void HostAuthorizer_RejectsANonElevatedOperatingSystemPrincipal()
    {
        var authorizer = new SystemHostRecoveryAuthorizer(new FixedPrivilegeProbe(false));

        var error = Assert.Throws<UnauthorizedAccessException>(authorizer.EnsureAuthorized);

        Assert.Contains("elevated", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnauthorizedHost_CannotReadInputOrChangeCredential()
    {
        var recovery = new RecordingRecoveryService();
        var console = new RecordingConsole([], []);
        var command = new ResetAdministratorPasswordCommand(
            new DeniedAuthorizer(),
            recovery,
            console);

        var exitCode = await command.ExecuteAsync("Administrator");

        Assert.Equal(3, exitCode);
        Assert.Equal(0, console.SecretReadCount);
        Assert.Null(recovery.SignInName);
        Assert.Contains(console.Errors, message => message.Contains("elevated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MismatchedConfirmation_DoesNotChangeCredential()
    {
        var recovery = new RecordingRecoveryService();
        var console = new RecordingConsole([], ["new password", "different password"]);
        var command = new ResetAdministratorPasswordCommand(
            new AllowedAuthorizer(),
            recovery,
            console);

        var exitCode = await command.ExecuteAsync("Administrator");

        Assert.Equal(2, exitCode);
        Assert.Null(recovery.SignInName);
        Assert.Contains(console.Errors, message => message.Contains("do not match", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AuthorizedReset_RevokesSessionsAndPrintsRotatedRecoveryCodes()
    {
        var recovery = new RecordingRecoveryService
        {
            RecoveryCodes = ["alpha-bravo", "charlie-delta"],
        };
        var console = new RecordingConsole([], ["new password", "new password"]);
        var command = new ResetAdministratorPasswordCommand(
            new AllowedAuthorizer(),
            recovery,
            console);

        var exitCode = await command.ExecuteAsync("Administrator");

        Assert.Equal(0, exitCode);
        Assert.Equal("Administrator", recovery.SignInName);
        Assert.Equal("new password", recovery.Password);
        Assert.Contains(console.Output, message => message.Contains("Every existing session has been revoked", StringComparison.Ordinal));
        Assert.Contains("alpha-bravo", console.Output);
        Assert.Contains("charlie-delta", console.Output);
    }

    [Fact]
    public async Task WithoutAName_TheAdministratorIsAskedForIt_AndABlankAnswerIsRefusedClearly()
    {
        var recovery = new RecordingRecoveryService { RecoveryCodes = ["alpha-bravo"] };
        var asked = new RecordingConsole(["Owner"], ["new password", "new password"]);
        var refused = new RecordingConsole([""], []);

        var askedExit = await new ResetAdministratorPasswordCommand(new AllowedAuthorizer(), recovery, asked).ExecuteAsync(null);
        var refusedExit = await new ResetAdministratorPasswordCommand(new AllowedAuthorizer(), recovery, refused).ExecuteAsync(null);

        Assert.Equal(0, askedExit);
        Assert.Equal("Owner", recovery.SignInName);
        Assert.Equal(2, refusedExit);
        Assert.Contains(refused.Errors, message => message.Contains("--name", StringComparison.Ordinal) && message.Contains("Nothing was changed", StringComparison.Ordinal));
        Assert.Equal(0, refused.SecretReadCount);
    }

    [Fact]
    public async Task ARefusedReset_SaysWhyAndChangesNothing()
    {
        var recovery = new RecordingRecoveryService { Refusal = "That account is not a server administrator." };
        var console = new RecordingConsole([], ["new password", "new password"]);

        var exitCode = await new ResetAdministratorPasswordCommand(new AllowedAuthorizer(), recovery, console).ExecuteAsync("Mary");

        Assert.Equal(3, exitCode);
        Assert.Contains("That account is not a server administrator.", console.Errors);
        Assert.Empty(console.Output);
    }

    [Fact]
    public void ResetPassword_TakesANameNotAnEmail_AndTheHelpDescribesTheLockedOutAdministratorPath()
    {
        Assert.False(TuvimaAdminApplication.AdminCommandOptions.TryParse(["auth", "reset-password", "--email", "a@b.c"], out _, out var error));
        Assert.Contains("--email", error, StringComparison.Ordinal);

        var console = new RecordingConsole([], []);
        TuvimaAdminApplication.WriteHelp(console);
        var help = string.Join("\n", console.Output);
        Assert.Contains("auth reset-password [--name <sign-in name>]", help, StringComparison.Ordinal);
        Assert.Contains("locked out", help, StringComparison.Ordinal);
        Assert.Contains("docker exec -it <container> tuvima-admin", help, StringComparison.Ordinal);
        Assert.DoesNotContain("email", help, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class AllowedAuthorizer : IHostRecoveryAuthorizer
    {
        public void EnsureAuthorized()
        {
        }
    }

    private sealed class DeniedAuthorizer : IHostRecoveryAuthorizer
    {
        public void EnsureAuthorized() => throw new UnauthorizedAccessException(
            "Host recovery requires an elevated terminal.");
    }

    private sealed class FixedPrivilegeProbe(bool allowed) : IHostPrivilegeProbe
    {
        public bool HasAdministrativeHostAccess() => allowed;
    }

    private sealed class RecordingRecoveryService : IHostAdministratorRecoveryService
    {
        public string? SignInName { get; private set; }
        public string? Password { get; private set; }
        public IReadOnlyList<string> RecoveryCodes { get; init; } = [];
        public string? Refusal { get; init; }

        public Task<IReadOnlyList<string>> ResetAdministratorPasswordFromHostAsync(
            string signInName,
            string newPassword,
            CancellationToken ct = default)
        {
            SignInName = signInName;
            Password = newPassword;
            if (Refusal is not null)
            {
                throw new UnauthorizedAccessException(Refusal);
            }

            return Task.FromResult(RecoveryCodes);
        }
    }

    private sealed class RecordingConsole(
        IEnumerable<string?> lines,
        IEnumerable<string> secrets) : IAdminConsole
    {
        private readonly Queue<string?> _lines = new(lines);
        private readonly Queue<string> _secrets = new(secrets);

        public List<string> Output { get; } = [];
        public List<string> Errors { get; } = [];
        public int SecretReadCount { get; private set; }

        public string? ReadLine(string prompt) => _lines.Dequeue();

        public string ReadSecret(string prompt)
        {
            SecretReadCount++;
            return _secrets.Dequeue();
        }

        public void WriteLine(string message) => Output.Add(message);

        public void WriteError(string message) => Errors.Add(message);
    }
}
