using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.EventsArgs;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EBuEf2IVU.Workers.Base;

public abstract class Worker
    : BackgroundService
{
    #region Protected Fields

    protected static readonly TimeSpan delay = TimeSpan.FromMilliseconds(10);

    protected readonly IConfiguration config;
    protected readonly IDatabaseConnector databaseConnector;
    protected readonly ILogger logger;
    protected readonly IStateHandler sessionStateHandler;

    protected EBuEfSession? ebuefSession;
    protected DateTime ivuDatum = DateTime.Today;
    protected DateTime sessionStart = DateTime.Now;

    #endregion Protected Fields

    #region Private Fields

    private StateType previousStateType;
    private CancellationTokenSource? sessionCancellationTokenSource;

    #endregion Private Fields

    #region Protected Constructors

    protected Worker(IConfiguration config, IStateHandler sessionStateHandler, IDatabaseConnector databaseConnector,
        ILogger logger)
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var assemblyInfo = assembly.GetName();

        var version = assemblyInfo.Version?.ToString(3);

        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation(
                "{name} (Version {version}) wird gestartet.",
                assemblyInfo.Name,
                version);
        }

        this.config = config;
        this.logger = logger;

        this.sessionStateHandler = sessionStateHandler;
        this.sessionStateHandler.SessionChangedEvent += OnSessionChanged;

        this.databaseConnector = databaseConnector;
    }

    #endregion Protected Constructors

    #region Protected Methods

    // Runs connection setup and worker loop side by side, a failure in either one stops the host.
    protected override sealed async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var failureSource = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        try
        {
            var connectionTask = InitializeConnectionAsync(failureSource.Token);

            // The worker loop depends on the initialized connector, so do not start it after an early failure.
            if (connectionTask.IsFaulted)
            {
                await connectionTask;
            }

            var pendingTasks = new List<Task>
            {
                connectionTask,
                RunWorkerAsync(failureSource.Token),
            };

            while (pendingTasks.Count > 0)
            {
                var completedTask = await Task.WhenAny(pendingTasks);
                pendingTasks.Remove(completedTask);

                await completedTask;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        { }
        catch (Exception exception)
        {
            if (logger.IsEnabled(LogLevel.Critical))
            {
                logger.LogCritical(
                    exception: exception,
                    message: "Der Worker ist fehlgeschlagen, der Dienst wird gestoppt: {message}",
                    exception.Message);
            }

            // A non-zero exit code marks the container as failed.
            Environment.ExitCode = 1;

            await failureSource.CancelAsync();

            throw;
        }
    }

    // Never faults, so callers may start it without awaiting it.
    protected async Task ApplySessionStateAsync(StateType stateType)
    {
        try
        {
            if (stateType == StateType.IsEnded)
            {
                CancelSession();
            }

            await HandleSessionStateAsync(stateType);
        }
        catch (OperationCanceledException)
        { }
        catch (Exception exception)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(
                    exception,
                    "Fehler beim Verarbeiten der Session-Änderung ({stateType}): {message}",
                    stateType,
                    exception.Message);
            }
        }
    }

    protected CancellationToken GetSessionCancellationToken(CancellationToken workerCancellationToken)
    {
        var previousSource = sessionCancellationTokenSource;

        sessionCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(workerCancellationToken);

        previousSource?.Dispose();

        return sessionCancellationTokenSource.Token;
    }

    protected abstract Task HandleSessionStateAsync(StateType stateType);

    protected async Task InitializeConnectionAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Die Datenbank-Verbindungen und der Session-State-Empfänger werden gestartet.");

        var connectionSettings = config.GetRequiredSettings<EBuEfDBConnectorSettings>(
            EBuEfDBConnectorSettings.SectionName);

        var connectionString = connectionSettings.GetDBConnectionString();

        databaseConnector.Initialize(
            connectionString: connectionString,
            retryTime: connectionSettings.RetryTime,
            cancellationToken: cancellationToken);

        var receiverSettings = config.GetRequiredSettings<StatusReceiverSettings>(
            StatusReceiverSettings.SectionName);

        var useMulticast = receiverSettings.UseMulticast(StatusReceiverSettings.EnvironmentFormat);

        if (useMulticast)
        {
            var host = receiverSettings.GetMCHost(StatusReceiverSettings.EnvironmentMCHost);
            var port = receiverSettings.GetMCPort(
                variableName: StatusReceiverSettings.EnvironmentMCPort,
                defaultPort: StatusReceiverSettings.MulticastPortDefault);

            sessionStateHandler.Initialize(
                host: host,
                port: port,
                retryTime: receiverSettings.RetryTime,
                startPattern: receiverSettings.StartPattern,
                statusPattern: receiverSettings.StatusPattern);
        }
        else
        {
            var host = receiverSettings.GetMQTTHost(StatusReceiverSettings.EnvironmentMQTTHost);
            var port = receiverSettings.GetMQTTPort(StatusReceiverSettings.EnvironmentMQTTPort);
            var topic = receiverSettings.GetMQTTTopic(StatusReceiverSettings.EnvironmentMQTTTopic);

            sessionStateHandler.Initialize(
                host: host,
                port: port,
                topic: topic,
                retryTime: receiverSettings.RetryTime,
                startPattern: receiverSettings.StartPattern,
                statusPattern: receiverSettings.StatusPattern);
        }

        await sessionStateHandler.ExecuteAsync(cancellationToken);
    }

    protected virtual async Task InitializeSessionAsync()
    {
        if (databaseConnector == default)
        {
            throw new ApplicationException(
                "Der Datenbank-Connector muss zuerst initialisiert werden.");
        }

        ebuefSession = await databaseConnector.GetEBuEfSessionAsync();

        if (ebuefSession != default)
        {
            ivuDatum = ebuefSession.IVUDatum;
            sessionStart = ivuDatum.Add(ebuefSession.SessionStart);

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(
                    "Die IVU-Sitzung läuft am {sessionDate:yyyy-MM-dd} um {sessionTime:HH:mm}.",
                    ivuDatum,
                    sessionStart);
            }
        }
    }

    // Must be called exactly once for every session state. A preparation after a running or paused
    // session is a restart, even without an "ended" telegram.
    protected bool IsSessionReset(StateType stateType)
    {
        var result = stateType == StateType.IsEnded
            || (stateType == StateType.InPreparation
                && (previousStateType == StateType.IsRunning || previousStateType == StateType.IsPaused));

        previousStateType = stateType;

        return result;
    }

    protected abstract Task RunWorkerAsync(CancellationToken workerCancellationToken);

    #endregion Protected Methods

    #region Private Methods

    private void CancelSession()
    {
        var source = sessionCancellationTokenSource;

        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The session was already replaced by a new one.
        }
    }

    private void OnSessionChanged(object? sender, StateChangedArgs e)
    {
        // Not awaited, the task handles all exceptions itself.
        _ = ApplySessionStateAsync(e.StateType);
    }

    #endregion Private Methods
}
