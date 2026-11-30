using System;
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

namespace EBuEf2IVU.Workers.Base
{
    public abstract class Worker
        : BackgroundService
    {
        #region Protected Fields

        protected static readonly TimeSpan delay = TimeSpan.FromMilliseconds(10);

        protected readonly IConfiguration config;
        protected readonly IDatabaseConnector databaseConnector;
        protected readonly ILogger logger;
        protected readonly IStateHandler sessionStateHandler;

        protected EBuEfSession ebuefSession;
        protected DateTime ivuDatum = DateTime.Today;
        protected DateTime sessionStart = DateTime.Now;

        #endregion Protected Fields

        #region Private Fields

        private CancellationTokenSource sessionCancellationTokenSource;

        #endregion Private Fields

        #region Protected Constructors

        protected Worker(IConfiguration config, IStateHandler sessionStateHandler, IDatabaseConnector databaseConnector,
            ILogger logger)
        {
            var assemblyInfo = Assembly.GetEntryAssembly().GetName();

            var version = $"{assemblyInfo.Version.Major}.{assemblyInfo.Version.Minor}.{assemblyInfo.Version.Build}";

            logger.LogInformation(
                "{name} (Version {version}) wird gestartet.",
                assemblyInfo.Name,
                version);

            this.config = config;
            this.logger = logger;

            this.sessionStateHandler = sessionStateHandler;
            this.sessionStateHandler.SessionChangedEvent += OnSessionChanged;

            this.databaseConnector = databaseConnector;
        }

        #endregion Protected Constructors

        #region Protected Methods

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

            var connectionSettings = config
                .GetSection(EBuEfDBConnectorSettings.SectionName)
                .Get<EBuEfDBConnectorSettings>();

            var connectionString = connectionSettings.GetDBConnectionString();

            databaseConnector.Initialize(
                connectionString: connectionString,
                retryTime: connectionSettings.RetryTime,
                cancellationToken: cancellationToken);

            var receiverSettings = config
                .GetSection(StatusReceiverSettings.SectionName)
                .Get<StatusReceiverSettings>();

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
                    server: host,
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

                logger.LogDebug(
                    "Die IVU-Sitzung läuft am {sessionDate} um {sessionTime}.",
                    ivuDatum.ToString("yyyy-MM-dd"),
                    sessionStart.ToString("HH:mm"));
            }
        }

        // Runs the connection initialization in the background and makes sure that its exceptions are observed and logged.
        protected async Task RunConnectionAsync(CancellationToken cancellationToken)
        {
            try
            {
                await InitializeConnectionAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            { }
            catch (Exception exception)
            {
                logger.LogCritical(
                    exception,
                    "Die Datenbank-Verbindungen und der Session-State-Empfänger konnten nicht gestartet werden: {message}",
                    exception.Message);
            }
        }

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

        private async void OnSessionChanged(object sender, StateChangedArgs e)
        {
            // An exception in an async void event handler would terminate the process.
            try
            {
                if (e.StateType == StateType.IsEnded)
                {
                    CancelSession();
                }

                await HandleSessionStateAsync(e.StateType);
            }
            catch (OperationCanceledException)
            { }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Fehler beim Verarbeiten der Session-Änderung ({stateType}): {message}",
                    e.StateType,
                    exception.Message);
            }
        }

        #endregion Private Methods
    }
}
