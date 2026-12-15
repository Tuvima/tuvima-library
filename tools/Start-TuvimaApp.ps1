param(
    [ValidateSet("Both", "Engine", "Dashboard")]
    [string]$Role = "Both",

    [switch]$NoBuild,
    [switch]$NoStop,
    [switch]$NoBrowser,
    [string]$TestMedia,
    [ValidateSet('Reingest', 'Fresh')][string]$ConfirmedReset
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$ConfigDir = Join-Path $RepoRoot "config"
$LogDir = Join-Path $RepoRoot "logs"
$EngineProject = Join-Path $RepoRoot "src/MediaEngine.Api/MediaEngine.Api.csproj"
$DashboardProject = Join-Path $RepoRoot "src/MediaEngine.Web/MediaEngine.Web.csproj"
$EngineDll = Join-Path $RepoRoot "src/MediaEngine.Api/bin/Debug/net10.0/MediaEngine.Api.dll"
$DashboardDll = Join-Path $RepoRoot "src/MediaEngine.Web/bin/Debug/net10.0/MediaEngine.Web.dll"
$LauncherMutex = $null
if (($TestMedia -and $ConfirmedReset) -or (($TestMedia -or $ConfirmedReset) -and ($Role -ne 'Both' -or $NoBuild))) {
    throw 'Choose one launch mode with a fresh Engine and Dashboard build.'
}

function Enter-TuvimaLauncher {
    $script:LauncherMutex = [System.Threading.Mutex]::new($false, "Local\TuvimaLibrary.DevLauncher")
    try {
        if (-not $script:LauncherMutex.WaitOne(0)) {
            Write-Host "A Tuvima Library launcher is already starting or supervising the app."
            Write-Host "Dashboard: http://localhost:5016"
            exit 0
        }
    }
    catch [System.Threading.AbandonedMutexException] {
        # The previous launcher terminated. This invocation now owns the lease.
    }
}

function Exit-TuvimaLauncher {
    if ($script:LauncherMutex) {
        try { $script:LauncherMutex.ReleaseMutex() } catch [System.ApplicationException] { }
        $script:LauncherMutex.Dispose()
        $script:LauncherMutex = $null
    }
}

function Test-TcpPortOpen([int]$Port) {
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $connect = $client.ConnectAsync([System.Net.IPAddress]::Loopback, $Port)
        return $connect.Wait(250) -and $client.Connected
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Set-TuvimaEngineUrls {
    # The Dashboard always uses the Engine's loopback HTTP port. Kestrel cannot
    # start either listener if the optional HTTPS listener has no certificate.
    $env:ASPNETCORE_URLS = "http://localhost:61495"
    if ($TestMedia) { return }

    $hasCertificate = $false
    try {
        & dotnet dev-certs https --check *> $null
        $hasCertificate = $LASTEXITCODE -eq 0
    }
    catch {
        Write-Verbose "Could not check the ASP.NET Core development certificate."
    }
    if ($hasCertificate) {
        $env:ASPNETCORE_URLS = "https://localhost:61494;http://localhost:61495"
    } else {
        Write-Host 'No usable development certificate. The Engine will use http://localhost:61495 only.'
    }
}

function Wait-ForTuvimaPortRelease {
    $ports = if ($env:ASPNETCORE_URLS -like '*https://localhost:61494*') { @(61494, 61495, 5016) } else { @(61495, 5016) }
    $deadline = [DateTimeOffset]::Now.AddSeconds(15)
    while ([DateTimeOffset]::Now -lt $deadline) {
        $occupied = @($ports | Where-Object { Test-TcpPortOpen $_ })
        if ($occupied.Count -eq 0) {
            return
        }
        Start-Sleep -Milliseconds 250
    }

    throw "Tuvima ports are still occupied after stopping the prior runtime: $($occupied -join ', ')."
}

function Stop-TuvimaProcesses {
    $processes = @()

    $processes += @(Get-Process -Name "MediaEngine.Api", "MediaEngine.Web" -ErrorAction SilentlyContinue)

    $dotnetProcesses = Get-CimInstance Win32_Process -Filter "name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $_.CommandLine -like "*MediaEngine.Api*" -or
            $_.CommandLine -like "*MediaEngine.Web*"
        }

    $launcherProcesses = Get-CimInstance Win32_Process -Filter "name = 'powershell.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            $_.ProcessId -ne $PID -and (
                $_.CommandLine -like "*Start-TuvimaApp.ps1*" -or
                $_.CommandLine -like "*dev-runtime*start-both.ps1*" -or
                $_.CommandLine -like "*dev-runtime*run-engine.ps1*" -or
                $_.CommandLine -like "*dev-runtime*run-dashboard.ps1*"
            )
        }

    foreach ($dotnet in $dotnetProcesses) {
        $process = Get-Process -Id $dotnet.ProcessId -ErrorAction SilentlyContinue
        if ($process) {
            $processes += $process
        }
    }

    foreach ($launcher in $launcherProcesses) {
        $process = Get-Process -Id $launcher.ProcessId -ErrorAction SilentlyContinue
        if ($process) {
            $processes += $process
        }
    }

    foreach ($process in @($processes | Sort-Object Id -Unique)) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit(10000) | Out-Null
        Write-Host "Stopped PID $($process.Id)"
    }

    Wait-ForTuvimaPortRelease
}

function Set-TuvimaEnvironment {
    $env:ASPNETCORE_ENVIRONMENT = "Development"
    $env:DOTNET_ENVIRONMENT = "Development"
    $env:DOTNET_CLI_USE_MSBUILDNOINPROCNODE = "1"
    $env:TUVIMA_CONFIG_DIR = $ConfigDir

    foreach ($name in @(
        "TUVIMA_DB_PATH",
        "TUVIMA_WATCH_FOLDER",
        "TUVIMA_LIBRARY_ROOT"
    )) {
        Remove-Item "Env:$name" -ErrorAction SilentlyContinue
    }

    # Pick up persisted workstation storage even when this terminal predates setup.
    foreach ($name in @("TUVIMA_MODELS_DIR", "TUVIMA_AI_RUNTIME_DIR")) {
        if (-not [Environment]::GetEnvironmentVariable($name, 'Process')) {
            $configured = [Environment]::GetEnvironmentVariable($name, 'User')
            if ($configured) { [Environment]::SetEnvironmentVariable($name, $configured, 'Process') }
        }
    }
}

function Build-Project([string]$ProjectPath) {
    if ($NoBuild) {
        return
    }

    & dotnet build $ProjectPath --no-restore --disable-build-servers -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

function Wait-ForEngine {
    param(
        [System.Diagnostics.Process]$Process,
        [string]$OutputLog,
        [string]$ErrorLog
    )

    # Protected corpora are hashed before any ingestion worker or HTTP listener starts.
    $startupSeconds = if (Test-Path -LiteralPath (Join-Path $ConfigDir 'real-media-harness.json')) { 3600 } elseif ($ConfirmedReset) { 900 } elseif ($TestMedia -eq 'all') { 300 } else { 90 }
    $startedAt = [DateTimeOffset]::Now
    $nextProgressAt = $startedAt
    if ($startupSeconds -eq 3600) {
        Write-Host "Starting with source protection enabled; full media verification continues in the background."
        Write-Host "Keep this Run command open; the Dashboard opens when the Engine is listening."
    }
    $deadline = [DateTimeOffset]::Now.AddSeconds($startupSeconds)
    while ([DateTimeOffset]::Now -lt $deadline) {
        if ($Process.HasExited) {
            Write-Host "Engine exited before becoming ready. Exit code: $($Process.ExitCode)"
            if (Test-Path $OutputLog) {
                Write-Host ""
                Write-Host "Engine output:"
                Get-Content -LiteralPath $OutputLog -Tail 80
            }
            if (Test-Path $ErrorLog) {
                Write-Host ""
                Write-Host "Engine errors:"
                Get-Content -LiteralPath $ErrorLog -Tail 80
            }
            exit $Process.ExitCode
        }

        if ([DateTimeOffset]::Now -ge $nextProgressAt) {
            $elapsed = [int]([DateTimeOffset]::Now - $startedAt).TotalSeconds
            Write-Host "Waiting for Engine startup ($elapsed seconds)..."
            if (Test-Path -LiteralPath $OutputLog) {
                Get-Content -LiteralPath $OutputLog -Tail 1 | ForEach-Object { Write-Host "  $_" }
            }
            $nextProgressAt = [DateTimeOffset]::Now.AddSeconds(15)
        }

        try {
            # The detailed readiness report is administrator-only. The public
            # liveness endpoint is the safe startup signal for the local launcher;
            # Dashboard readiness then verifies that it can reach this endpoint.
            $status = Invoke-RestMethod -Uri "http://localhost:61495/health/live" -TimeoutSec 2
            if ([string]$status -eq "Healthy") {
                return
            }
        }
        catch {
            Start-Sleep -Seconds 2
        }
    }

    Write-Host "Timed out waiting for Engine liveness at http://localhost:61495/health/live."
    Write-Host "Engine output log: $OutputLog"
    Write-Host "Engine error log:  $ErrorLog"
    Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue
    exit 1
}

function Wait-ForDashboard {
    param(
        [System.Diagnostics.Process]$Process,
        [string]$OutputLog,
        [string]$ErrorLog
    )

    $startedAt = [DateTimeOffset]::Now
    $nextProgressAt = $startedAt
    # The first Dashboard start on a fresh data store can be slow; wait up to 5 minutes.
    $deadline = [DateTimeOffset]::Now.AddSeconds(300)
    while ([DateTimeOffset]::Now -lt $deadline) {
        if ($Process.HasExited) {
            Write-Host "Dashboard exited before becoming ready. Exit code: $($Process.ExitCode)"
            if (Test-Path $OutputLog) {
                Write-Host ""
                Write-Host "Dashboard output:"
                Get-Content -LiteralPath $OutputLog -Tail 80
            }
            if (Test-Path $ErrorLog) {
                Write-Host ""
                Write-Host "Dashboard errors:"
                Get-Content -LiteralPath $ErrorLog -Tail 80
            }
            exit $Process.ExitCode
        }

        if ([DateTimeOffset]::Now -ge $nextProgressAt) {
            $elapsed = [int]([DateTimeOffset]::Now - $startedAt).TotalSeconds
            Write-Host "Waiting for Dashboard startup ($elapsed seconds)..."
            $nextProgressAt = [DateTimeOffset]::Now.AddSeconds(15)
        }

        try {
            # DashboardBinding uses IPv4. Trying ::1 first can consume the whole two-second timeout on Windows.
            $status = Invoke-RestMethod -Uri "http://127.0.0.1:5016/health/ready" -TimeoutSec 2
            if ([string]$status -in @("healthy", "degraded")) {
                return $true
            }
        }
        catch {
            Start-Sleep -Seconds 1
        }
    }

    # Not an error that justifies stopping everything: the Dashboard is still running and may just be slow.
    Write-Host "The Dashboard has not answered its readiness check yet (waited 5 minutes)."
    Write-Host "It is still running and the app is left up; try http://localhost:5016 in a minute."
    Write-Host "Dashboard output log: $OutputLog"
    Write-Host "Dashboard error log:  $ErrorLog"
    return $false
}

if ($Role -eq "Both") {
    Enter-TuvimaLauncher

    try {
        Set-TuvimaEngineUrls
        if ($NoStop -or $TestMedia -or $ConfirmedReset) {
            Wait-ForTuvimaPortRelease
        } else {
            Stop-TuvimaProcesses
        }

        $engineArguments = @("`"$EngineDll`"")
        if ($TestMedia) {
            if ($TestMedia -cnotmatch '^[a-z_]+$') { throw 'Invalid test media.' }
            $run = Join-Path $RepoRoot ('.tmp\launch\' + [Guid]::NewGuid().ToString('N'))
            $LogDir = Join-Path $run 'logs'
            $ConfigDir = Join-Path $run 'config'
            # The Engine locates the install key before it redirects data to the new test folder.
            foreach ($item in Get-ChildItem Env:TUVIMA_*) {
                if ($item.Name -notin 'TUVIMA_DATA_DIR','TUVIMA_SECRETS_KEY','TUVIMA_SECRETS_KEY_FILE') {
                    Remove-Item -LiteralPath "Env:$($item.Name)"
                }
            }
            $env:TUVIMA_LOG_DIR = $LogDir
            $env:TUVIMA_MODELS_DIR = Join-Path $run 'models'
            $env:TUVIMA_AI_RUNTIME_DIR = Join-Path $run 'ai-runtime'
            $env:TUVIMA_BACKUP_DIR = Join-Path $run 'backups'
            $env:TUVIMA_DATA_PROTECTION_DIR = Join-Path $run 'keys'
            $engineArguments += "--launch-samples=$TestMedia"
            Write-Host "Isolated test library ($TestMedia): $run"
        } elseif ($ConfirmedReset -eq 'Reingest') {
            $engineArguments += '--reingest-confirmed'
        } elseif ($ConfirmedReset -eq 'Fresh') {
            $engineArguments += '--fresh-database-confirmed'
        }
        Set-TuvimaEnvironment
        New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
        Write-Host "Config dir: $ConfigDir"
        Write-Host "Engine:     http://localhost:61495 (this computer only)"
        Write-Host "Dashboard: http://localhost:5016"

        Build-Project $EngineProject
        Build-Project $DashboardProject

        $engineOut = Join-Path $LogDir "codex-run-engine.out.log"
        $engineErr = Join-Path $LogDir "codex-run-engine.err.log"
        $dashboardOut = Join-Path $LogDir "codex-run-dashboard.out.log"
        $dashboardErr = Join-Path $LogDir "codex-run-dashboard.err.log"
        Remove-Item -LiteralPath $engineOut, $engineErr, $dashboardOut, $dashboardErr -Force -ErrorAction SilentlyContinue

        # The path is quoted so a repo folder with spaces (for example "E:\Source Code") still launches.
        $engineProcess = Start-Process -FilePath "dotnet" `
            -ArgumentList $engineArguments `
            -PassThru `
            -WindowStyle Hidden `
            -RedirectStandardOutput $engineOut `
            -RedirectStandardError $engineErr `
            -WorkingDirectory $RepoRoot
        $dashboardProcess = $null

        try {
            Wait-ForEngine -Process $engineProcess -OutputLog $engineOut -ErrorLog $engineErr
            if ($ConfirmedReset -or $TestMedia) {
                Get-Content -LiteralPath $engineOut | Where-Object {
                    $_ -match '^(Database backup|Previous database|Some test files may wait for provider setup):'
                } | ForEach-Object { Write-Host $_ }
            }

            $env:TUVIMA_ENGINE_URL = "http://localhost:61495"
            if ($TestMedia) {
                $env:TUVIMA_DATA_DIR = Join-Path $run 'data'
                Remove-Item Env:TUVIMA_SECRETS_KEY, Env:TUVIMA_SECRETS_KEY_FILE -ErrorAction SilentlyContinue
                $env:ASPNETCORE_URLS = 'http://localhost:5016'
            } else {
                # The normal Dashboard honours Settings > Network.
                Remove-Item Env:ASPNETCORE_URLS -ErrorAction SilentlyContinue
            }
            $dashboardProcess = Start-Process -FilePath "dotnet" `
                -ArgumentList @("`"$DashboardDll`"") `
                -PassThru `
                -WindowStyle Hidden `
                -RedirectStandardOutput $dashboardOut `
                -RedirectStandardError $dashboardErr `
                -WorkingDirectory $RepoRoot

            $dashboardReady = Wait-ForDashboard -Process $dashboardProcess -OutputLog $dashboardOut -ErrorLog $dashboardErr

            Write-Host ""
            Write-Host $(if ($dashboardReady) { "Tuvima Library is ready." } else { "Tuvima Library is running (the Dashboard is still starting)." })
            Write-Host "Engine:    http://localhost:61495 (this computer only)"
            Write-Host "Dashboard: http://localhost:5016"
            Write-Host "Logs:      $LogDir"
            Write-Host "Stop this command to stop both services."
            Write-Host ""

            if (-not $NoBrowser) {
                Start-Process "http://localhost:5016"
            }

            while (-not $engineProcess.HasExited -and -not $dashboardProcess.HasExited) {
                Start-Sleep -Seconds 1
            }

            if ($engineProcess.HasExited) {
                Write-Host "Engine stopped unexpectedly. Exit code: $($engineProcess.ExitCode)"
                exit $engineProcess.ExitCode
            }

            Write-Host "Dashboard stopped unexpectedly. Exit code: $($dashboardProcess.ExitCode)"
            exit $dashboardProcess.ExitCode
        }
        finally {
            if ($dashboardProcess -and -not $dashboardProcess.HasExited) {
                Stop-Process -Id $dashboardProcess.Id -Force -ErrorAction SilentlyContinue
                Write-Host "Stopped Dashboard PID $($dashboardProcess.Id)"
            }
            if ($engineProcess -and -not $engineProcess.HasExited) {
                Stop-Process -Id $engineProcess.Id -Force -ErrorAction SilentlyContinue
                Write-Host "Stopped Engine PID $($engineProcess.Id)"
            }
        }
    }
    finally {
        Exit-TuvimaLauncher
    }
}

Set-TuvimaEnvironment

if ($Role -eq "Engine") {
    Set-TuvimaEngineUrls
    Build-Project $EngineProject
    & dotnet $EngineDll
    exit $LASTEXITCODE
}

$env:TUVIMA_ENGINE_URL = "http://localhost:61495"
Remove-Item Env:ASPNETCORE_URLS -ErrorAction SilentlyContinue
Build-Project $DashboardProject
& dotnet $DashboardDll
exit $LASTEXITCODE
