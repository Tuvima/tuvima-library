using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaEngine.Api.Tests.WorldQualification;

// Used only by the unpublished operator console. The Library hosts cannot reference this assembly.
public static class WorldOperator
{
    private const string Model = "Qwen_3_4b-Q6_K";
    private const string Transport = "dotnet-choice-2-sse-v1";

    internal sealed record Approval(Guid Run, string Operator, string FreezeSha256, string InstallationSha256,
        string TransportId, int Limit, DateTimeOffset Until, bool InstallationChecked, bool TransportReviewed, bool ScoredCalls);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 1000000)
        {
            throw new InvalidDataException();
        }
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal static bool Approved(Approval approval, string identity, string freeze, string setup, DateTimeOffset now) =>
        approval.Run != Guid.Empty && !string.IsNullOrWhiteSpace(identity) && approval.Operator == identity &&
        approval.FreezeSha256 == freeze && approval.InstallationSha256 == setup && approval.TransportId == Transport &&
        approval.Limit is >= 1 and <= 288 && approval.Until > now && approval.Until <= now.AddHours(4) &&
        approval.InstallationChecked && approval.TransportReviewed && approval.ScoredCalls;

    private static async Task VerifyReviewsAsync(string[] files, CancellationToken ct)
    {
        var start = new ProcessStartInfo("node")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(Path.GetFullPath("tools/world-review/review.mjs"));
        start.ArgumentList.Add("verify");
        foreach (var path in files)
        {
            start.ArgumentList.Add(path);
        }
        using var child = Process.Start(start) ?? throw new InvalidOperationException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var output = child.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = child.StandardError.ReadToEndAsync(timeout.Token);
            await child.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, errors);
            if (child.ExitCode != 0)
            {
                throw new InvalidDataException();
            }
            using var verified = JsonDocument.Parse(await output);
            if (!verified.RootElement.GetProperty("labelReviewComplete").GetBoolean())
            {
                throw new InvalidDataException();
            }
        }
        finally
        {
            Stop(child);
        }
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit();
        }
    }

    internal static async Task<bool> ReadyAsync(int port, string token, string modelPath, Func<bool> alive, CancellationToken ct)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null
        })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(4),
            MaxResponseContentBufferSize = 1048576
        };
        var wait = Stopwatch.StartNew();
        while (alive() && wait.Elapsed < TimeSpan.FromSeconds(90))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var status = await client.GetAsync("health", ct);
                if (status.StatusCode == HttpStatusCode.OK)
                {
                    break;
                }
                if (status.StatusCode != HttpStatusCode.ServiceUnavailable)
                {
                    return false;
                }
            }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                // Readiness polling is confined to the newly started child. Never retry inference.
            }
            await Task.Delay(250, ct);
        }
        if (!alive() || wait.Elapsed >= TimeSpan.FromSeconds(90))
        {
            return false;
        }
        using var anonymous = await client.GetAsync("v1/models", ct);
        if (anonymous.StatusCode != HttpStatusCode.Unauthorized || !alive())
        {
            return false;
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var models = JsonDocument.Parse(await client.GetByteArrayAsync("v1/models", ct));
        using var props = JsonDocument.Parse(await client.GetByteArrayAsync("props", ct));
        using var slots = JsonDocument.Parse(await client.GetByteArrayAsync("slots", ct));
        var data = models.RootElement.GetProperty("data");
        return alive() && data.GetArrayLength() == 1 && data[0].GetProperty("id").GetString() == Model &&
            Path.GetFullPath(props.RootElement.GetProperty("model_path").GetString()!) == modelPath &&
            slots.RootElement.GetArrayLength() == 1 && !slots.RootElement[0].GetProperty("is_processing").GetBoolean() &&
            slots.RootElement[0].GetProperty("n_ctx").GetInt32() == 8192;
    }

    private static async Task<FileStream> VerifiedArtifactAsync(string path, string sha, CancellationToken ct)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            if (!actual.Equals(sha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException();
            }
            return file;
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    internal static ProcessStartInfo Server(string executable, string model, int port, string token, string directory)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment.Clear();
        foreach (string name in new[] { "SystemRoot", "WINDIR", "PATH", "TEMP", "TMP", "ProgramData" })
        {
            start.Environment[name] = Environment.GetEnvironmentVariable(name);
        }
        start.Environment["LLAMA_API_KEY"] = token;
        start.Environment["HF_HUB_OFFLINE"] = "1";
        start.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        foreach (string argument in new[] { "-m", model, "--host", "127.0.0.1", "--port",
            port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--alias", Model, "-c", "8192",
            "-np", "1", "-t", "2", "-tb", "2", "--no-webui", "--no-mmproj", "--offline",
            "--slots", "--cache-ram", "0", "--reasoning", "off", "--log-disable" })
        {
            start.ArgumentList.Add(argument);
        }
        return start;
    }

    internal static FileStream Reserve(string directory, Guid run)
    {
        var root = Directory.CreateDirectory(directory);
        if (root.LinkTarget != null || File.Exists(Path.Combine(directory, run.ToString("N") + ".jsonl")))
        {
            throw new InvalidOperationException();
        }
        var marker = new FileStream(Path.Combine(directory, run.ToString("N") + ".started"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        marker.Flush(true);
        return marker;
    }

    private static async Task<int> ExecuteReviewedAsync(string[] args, CancellationToken ct)
    {
        string[] files = args[1..6].Select(Path.GetFullPath).ToArray();
        var originals = files.Select(path => Hash(Read(path))).ToArray();
        bool Unchanged() => files.Select(path => Hash(Read(path))).SequenceEqual(originals);
        await VerifyReviewsAsync(files, ct);
        using var setup = JsonDocument.Parse(Read(files[1]));
        var installation = setup.RootElement;
        if (!Unchanged() || installation.GetProperty("choiceContract").GetString() != WorldEvaluation.Contract ||
            installation.GetProperty("manifest").GetString() != WorldEvaluation.Manifest)
        {
            return 2;
        }
        if (args[0] == "verify")
        {
            Console.WriteLine($"Review verified. FreezeSha256={originals[4]} InstallationSha256={originals[1]}. No inference.");
            return 0;
        }

        // Scored mode requires a separately recorded approval and a present local operator.
        if (!OperatingSystem.IsWindows() || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            return 2;
        }
        string identity = Environment.UserDomainName + "\\" + Environment.UserName;
        string approvalFile = Path.GetFullPath(args[6]);
        byte[] bytes = Read(approvalFile);
        var approval = JsonSerializer.Deserialize<Approval>(bytes, new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        });
        if (approval == null || !Approved(approval, identity, originals[4], originals[1], DateTimeOffset.UtcNow))
        {
            return 2;
        }

        var port = int.Parse(installation.GetProperty("loopback").GetString()!.Split(':')[1].Split(' ')[0],
            System.Globalization.CultureInfo.InvariantCulture);
        var permit = new EvaluationPermit(approval.Run, port, Model, originals[1], originals[4],
            WorldEvaluation.Manifest, WorldEvaluation.Contract, approval.Until, approval.Limit);
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tuvima", "WorldEvaluation");
        bool Current() => !ct.IsCancellationRequested && DateTimeOffset.UtcNow < approval.Until &&
            File.Exists(approvalFile) && Read(approvalFile).SequenceEqual(bytes) && Unchanged();
        var model = Path.GetFullPath(args[7]);
        var executable = Path.GetFullPath(args[8]);
        await using var weights = await VerifiedArtifactAsync(model, installation.GetProperty("modelSHA256").GetString()!, ct);
        await using var binary = await VerifiedArtifactAsync(executable, installation.GetProperty("serverSHA256").GetString()!, ct);
        await using var backend = await VerifiedArtifactAsync(args[9], installation.GetProperty("backendSHA256").GetString()!, ct);
        Console.WriteLine($"Start {Model} on loopback port {port} for up to {permit.Limit} synthetic calls until {permit.Until:u}?");
        Console.WriteLine($"Confirm installation, independent reviews and budget by typing RUN {approval.Run:D}");
        if (Console.ReadLine() != $"RUN {approval.Run:D}" || !Current())
        {
            return 2;
        }

        using var reservation = Reserve(directory, permit.Run);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var remaining = approval.Until - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero || remaining > TimeSpan.FromHours(4))
        {
            return 2;
        }
        deadline.CancelAfter(remaining);
        using (var probe = new TcpListener(IPAddress.Loopback, port))
        {
            probe.ExclusiveAddressUse = true;
            probe.Start();
        }

        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var server = Process.Start(Server(executable, model, port, secret, directory)) ?? throw new InvalidOperationException();
        try
        {
            server.PriorityClass = ProcessPriorityClass.BelowNormal;
            _ = server.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            _ = server.StandardError.BaseStream.CopyToAsync(Stream.Null);
            bool Alive() => !server.HasExited && Current();
            if (!await ReadyAsync(port, secret, model, Alive, deadline.Token))
            {
                return 2;
            }

            var run = new WorldEvaluation();
            bool met = await run.RunAsync(directory, permit, () => Alive() ? permit : null, secret, deadline.Token,
                () => EvaluationResources.Read(server));
            Console.WriteLine($"Attempts {run.Attempts}. Per-pass thresholds met {met}. Qualification remains pending.");
            return met ? 0 : 3;
        }
        finally
        {
            Stop(server);
        }
    }

    public static async Task<int> ExecuteAsync(string[] args, CancellationToken ct)
    {
        try
        {
            if (args is ["simulate"])
            {
                var fixture = new WorldEvaluationTests();
                try
                {
                    await fixture.InitializeAsync();
                    await fixture.ThreePassLoopbackOracleExercisesOnlyEligibleRequests();
                    Console.WriteLine("Scripted loopback only. 288 synthetic requests, zero model calls. No qualification.");
                    return 0;
                }
                finally
                {
                    await fixture.DisposeAsync();
                }
            }
            if (args is { Length: 6 } && args[0] == "verify" || args is { Length: 10 } && args[0] == "run")
            {
                return await ExecuteReviewedAsync(args, ct);
            }
            Console.Error.WriteLine("Choose simulate, verify or run. See tools/WorldEvaluationLauncher/README.md.");
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Evaluation stopped. Check the local approval, reviewed files, owned service and ledger. Never replay an interrupted run.");
        }
        return 2;
    }
}
