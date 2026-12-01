using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>How long the ingestion engine lives and the background work it owns: the shutdown signal, and the tasks that are drained when it stops.</summary>
public sealed class IngestionLifetime
{
    private readonly object _ownedTasksLock = new();
    private readonly Dictionary<Task, string> _ownedTasks = [];
    private readonly CancellationTokenSource _shutdownCts = new();
    private CancellationTokenSource? _executeCts;
    private int _disposeState;
    private readonly ILogger<IngestionEngine> _logger;

    public IngestionLifetime(
        ILogger<IngestionEngine> logger)
    {
        _logger = logger;
    }

    internal void TrackBackgroundTask(Task task, string operation)
    {
        lock (_ownedTasksLock)
        {
            _ownedTasks[task] = operation;
        }

        task.GetAwaiter().OnCompleted(() => CompleteBackgroundTask(task));
    }

    internal void CompleteBackgroundTask(Task task)
    {
        string operation;
        lock (_ownedTasksLock)
        {
            operation = _ownedTasks.Remove(task, out var trackedOperation)
                ? trackedOperation
                : "background operation";
        }

        if (task.IsFaulted)
        {
            _logger.LogError(
                task.Exception?.GetBaseException(),
                "IngestionEngine owned {Operation} failed.",
                operation);
        }
    }

    internal async Task DrainOwnedTasksAsync(CancellationToken ct)
    {
        Task[] tasks;
        lock (_ownedTasksLock)
        {
            tasks = _ownedTasks.Keys.ToArray();
        }

        if (tasks.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(tasks).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (LifetimeToken.IsCancellationRequested)
        {
            // Expected: stopping cancels polling, recovery, and delayed retries.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "One or more owned ingestion background operations failed during shutdown.");
        }
        finally
        {
            lock (_ownedTasksLock)
            {
                foreach (var completed in tasks.Where(task => task.IsCompleted))
                {
                    _ownedTasks.Remove(completed);
                }
            }
        }
    }

    /// <summary>Raised once the engine is asked to stop.</summary>
    internal CancellationToken Token => _shutdownCts.Token;

    private CancellationToken LifetimeToken => _shutdownCts.Token;

    /// <summary>True once the engine is disposed or has been asked to stop.</summary>
    internal bool IsStopping => Volatile.Read(ref _disposeState) != 0 || _shutdownCts.IsCancellationRequested;

    /// <summary>How many owned background tasks are running.</summary>
    internal int OwnedTaskCount
    {
        get
        {
            lock (_ownedTasksLock)
            {
                return _ownedTasks.Count;
            }
        }
    }

    /// <summary>The token a run of the engine works under: the host's stopping token and the engine's own shutdown signal.</summary>
    internal CancellationToken StartRun(CancellationToken stoppingToken)
    {
        _executeCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _shutdownCts.Token);
        return _executeCts.Token;
    }

    internal void Cancel() => _shutdownCts.Cancel();

    internal void MarkDisposed() => Interlocked.Exchange(ref _disposeState, 1);

    internal void DisposeSignals()
    {
        _executeCts?.Dispose();
        _executeCts = null;
        _shutdownCts.Dispose();
    }
}
