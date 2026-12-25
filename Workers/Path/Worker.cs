using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.EventsArgs;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using EnumerableExtensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;

namespace EBuEf2IVU.Workers.Path;

public class Worker
    : Base.Worker
{
    #region Private Fields

    private const string MessageTypePaths = "Zugtrassen";

    private static readonly Lock initializationLock = new();

    private readonly IMessage2TrainRunConverter messageConverter;
    private readonly IMQTTReceiver mqttReceiver;
    private readonly IMulticastReceiver multicastReceiver;
    private readonly ITrainPathSender trainPathSender;

    private (string SessionKey, DateTime IVUDatum, DayOfWeek Wochentag)? importedSession;
    private StateType previousStateType;

    #endregion Private Fields

    #region Public Constructors

    public Worker(IConfiguration config, IStateHandler sessionStateHandler, IDatabaseConnector databaseConnector,
        IMulticastReceiver multicastReceiver, IMQTTReceiver mqttReceiver, IMessage2TrainRunConverter messageConverter,
        ITrainPathSender trainPathSender, ILogger<Worker> logger)
        : base(config: config, sessionStateHandler: sessionStateHandler, databaseConnector: databaseConnector,
              logger: logger)
    {
        this.multicastReceiver = multicastReceiver;
        this.multicastReceiver.MessageReceivedEvent += OnMessageReceived;

        this.mqttReceiver = mqttReceiver;
        this.mqttReceiver.MessageReceivedEvent += OnMessageReceived;

        this.messageConverter = messageConverter;
        this.trainPathSender = trainPathSender;
    }

    #endregion Public Constructors

    #region Protected Methods

    protected override async Task HandleSessionStateAsync(StateType stateType)
    {
        // A preparation after a running or paused session is a restart, even without an "ended" telegram.
        var isRestart = stateType == StateType.InPreparation
            && (previousStateType == StateType.IsRunning || previousStateType == StateType.IsPaused);
        previousStateType = stateType;

        if (stateType == StateType.IsEnded || isRestart)
        {
            importedSession = default;
        }

        if (stateType == StateType.InPreparation || stateType == StateType.IsRunning)
        {
            await InitializeSessionAsync();

            lock (initializationLock)
            {
                SendInitialPathes();
            }
        }
    }

    protected override async Task RunWorkerAsync(CancellationToken workerCancellationToken)
    {
        var pathReceiver = GetPathReceiver();

        await InitializePathSenderAsync();

        while (!workerCancellationToken.IsCancellationRequested)
        {
            _ = HandleSessionStateAsync(
                stateType: sessionStateHandler.StateType);

            var sessionCancellationToken = GetSessionCancellationToken(
                workerCancellationToken: workerCancellationToken);

            var receiverTask = default(Task);
            var senderTask = default(Task);

            while (!sessionCancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (ebuefSession != default
                        && (sessionStateHandler?.StateType == StateType.InPreparation
                        || sessionStateHandler?.StateType == StateType.IsRunning))
                    {
                        receiverTask ??= pathReceiver.ExecuteAsync(
                            cancellationToken: sessionCancellationToken);

                        senderTask ??= trainPathSender.ExecuteAsync(sessionCancellationToken);
                    }

                    // Waiting on the tasks would spin, the MQTT receiver task completes after subscribing.
                    await Task.Delay(
                        delay: delay,
                        cancellationToken: sessionCancellationToken);
                }
                catch (TaskCanceledException)
                { }
            }

            importedSession = default;

            logger.LogInformation(
                "EBuEf2IVUPath wird gestoppt.");
        }
    }

    #endregion Protected Methods

    #region Private Methods

    private async Task<IEnumerable<string>> GetLocationShortnamesAsync(TrainPathSenderSettings senderSettings)
    {
        var locationTypes = senderSettings.LocationTypes?.Split(
            separator: TrainPathSenderSettings.SettingsSeparator,
            options: StringSplitOptions.RemoveEmptyEntries);

        var result = await databaseConnector.GetLocationShortnamesAsync(
            locationTypes: locationTypes);

        if (result.AnyItem())
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(
                    "Es werden nur die folgenden Netzpunkte als Trassenpunkte importiert: {locations}",
                    result.Merge());
            }
        }

        return result;
    }

    private IMessageReceiver GetPathReceiver()
    {
        logger.LogInformation(
            "Der Nachrichten-Empfänger von EBuEf2IVUPath wird gestartet.");

        var receiverSettings = config
            .GetSection(TrainPathReceiverSettings.SectionName)
            .Get<TrainPathReceiverSettings>();

        var useMulticast = receiverSettings.UseMulticast(TrainPathReceiverSettings.EnvironmentFormat);

        if (useMulticast)
        {
            var host = receiverSettings.GetMCHost(TrainPathReceiverSettings.EnvironmentMCHost);
            var port = receiverSettings.GetMCPort(
                variableName: TrainPathReceiverSettings.EnvironmentMCPort,
                defaultPort: TrainPathReceiverSettings.MulticastPortDefault);

            multicastReceiver.Initialize(
                host: host,
                port: port,
                retryTime: receiverSettings.RetryTime,
                messageType: MessageTypePaths);

            return multicastReceiver;
        }
        else
        {
            var host = receiverSettings.GetMQTTHost(TrainPathReceiverSettings.EnvironmentMQTTHost);
            var port = receiverSettings.GetMQTTPort(TrainPathReceiverSettings.EnvironmentMQTTPort);
            var topic = receiverSettings.GetMQTTTopic(TrainPathReceiverSettings.EnvironmentMQTTTopic);

            mqttReceiver.Initialize(
                server: host,
                port: port,
                topic: topic,
                retryTime: receiverSettings.RetryTime,
                messageType: MessageTypePaths);

            return mqttReceiver;
        }
    }

    private async Task InitializePathSenderAsync()
    {
        logger.LogInformation(
            "Der Trassen-Sender von EBuEf2IVUPath wird gestartet.");

        var settings = config
            .GetSection(TrainPathSenderSettings.SectionName)
            .Get<TrainPathSenderSettings>();

        var ignoreTrainTypes = settings.IgnoreTrainTypes?.Split(
            separator: TrainPathSenderSettings.SettingsSeparator,
            options: StringSplitOptions.RemoveEmptyEntries);

        var locationShortnames = await GetLocationShortnamesAsync(settings);

        var host = settings.GetIVUAppServerHost();
        var port = settings.GetIVUAppServerPort();
        var isHttps = settings.IsIVUAppServerHttps();

        trainPathSender.Initialize(
            host: host,
            port: port,
            isHttps: isHttps,
            username: settings.Username,
            password: settings.Password,
            path: settings.Path,
            retryTime: settings.RetryTime,
            timeoutInSecs: settings.TimeoutInSecs,
            infrastructureManager: settings.InfrastructureManager,
            orderingTransportationCompany: settings.OrderingTransportationCompany,
            stoppingReasonStop: settings.StoppingReasonStop,
            stoppingReasonPass: settings.StoppingReasonPass,
            trainPathStateRun: settings.TrainPathStateRun,
            trainPathStateAltered: settings.TrainPathStateAltered,
            trainPathStateCancelled: settings.TrainPathStateCancelled,
            importProfile: settings.ImportProfile,
            ignoreTrainTypes: ignoreTrainTypes,
            locationShortnames: locationShortnames,
            logRequests: settings.LogRequests);
    }

    private void OnMessageReceived(object sender, MessageReceivedArgs e)
    {
        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug(
                "Zugtrassen-Nachricht empfangen: {content}",
                e.Content);
        }

        try
        {
            var messages = JsonConvert.DeserializeObject<TrainPathMessage[]>(e.Content);
            var trainRuns = messageConverter.Convert(
                messages: messages);

            if (trainRuns.AnyItem())
            {
                trainPathSender.Add(
                    trainRuns: trainRuns);
            }
            else
            {
                logger.LogDebug(
                    "Die Zugtrassen-Nachricht hat keine Fahrten enthalten.");
            }
        }
        catch (JsonReaderException readerException)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(
                    readerException,
                    "Die Nachricht kann nicht gelesen werden: {message}",
                    readerException.Message);
            }
        }
        catch (JsonSerializationException serializationException)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(
                    serializationException,
                    "Die Nachricht kann nicht in eine Zugtrasse umgeformt werden: {message}",
                    serializationException.Message);
            }
        }
    }

    private void SendInitialPathes()
    {
        if (ebuefSession == default)
        {
            logger.LogWarning(
                "Das initiale Sitzungsupdate wurde bisher nicht empfangen. " +
                "Daher können keine Zugtrassen importiert werden.");
        }
        else
        {
            // The sender needs the current session before any train run of this session is added.
            trainPathSender.SetSession(
                ivuDatum: ebuefSession.IVUDatum,
                sessionKey: ebuefSession.SessionKey);

            var currentSession = (ebuefSession.SessionKey, ebuefSession.IVUDatum, ebuefSession.Wochentag);

            if (importedSession != currentSession)
            {
                logger.LogInformation(
                    "Die initialen Zugtrassen werden importiert.");

                var senderSettings = config
                    .GetSection(TrainPathSenderSettings.SectionName)
                    .Get<TrainPathSenderSettings>();

                var trainRuns = Task.Run(() => databaseConnector.GetTrainRunsSessionAsync(
                    weekday: ebuefSession.Wochentag,
                    preferPrognosis: senderSettings.PreferPrognosis)).Result;

                if (trainRuns.AnyItem())
                {
                    trainPathSender.Add(
                        trainRuns: trainRuns);

                    importedSession = currentSession;
                }
                else
                {
                    logger.LogInformation(
                        "In der Datenbank sind keine Züge eingetragen.");
                }
            }
        }
    }

    #endregion Private Methods
}
