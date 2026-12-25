using System;
using System.Collections.Generic;
using System.Linq;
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

    private static readonly SemaphoreSlim initializationSemaphore = new(
        initialCount: 1,
        maxCount: 1);

    private readonly IMessage2TrainRunConverter messageConverter;
    private readonly IMQTTReceiver mqttReceiver;
    private readonly IMulticastReceiver multicastReceiver;
    private readonly ITrainPathSender trainPathSender;

    private SessionId? importedSession;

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

    #region Public Methods

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Since .NET 10 ExecuteAsync runs in the background, the sender must be ready before any event arrives.
        InitializePathSender();

        return base.StartAsync(cancellationToken);
    }

    #endregion Public Methods

    #region Protected Methods

    protected override async Task HandleSessionStateAsync(StateType stateType)
    {
        if (IsSessionReset(stateType))
        {
            importedSession = default;
        }

        if (stateType == StateType.InPreparation || stateType == StateType.IsRunning)
        {
            await InitializeSessionAsync();

            await initializationSemaphore.WaitAsync();

            try
            {
                await SendInitialPathesAsync();
            }
            finally
            {
                initializationSemaphore.Release();
            }
        }
    }

    protected override async Task RunWorkerAsync(CancellationToken workerCancellationToken)
    {
        var pathReceiver = GetPathReceiver();

        while (!workerCancellationToken.IsCancellationRequested)
        {
            _ = ApplySessionStateAsync(sessionStateHandler.StateType);

            var sessionCancellationToken = GetSessionCancellationToken(
                workerCancellationToken: workerCancellationToken);

            var receiverTask = default(Task);
            var senderTask = default(Task);

            while (!sessionCancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (ebuefSession != default
                        && (sessionStateHandler.StateType == StateType.InPreparation
                        || sessionStateHandler.StateType == StateType.IsRunning))
                    {
                        receiverTask ??= pathReceiver.ExecuteAsync(
                            cancellationToken: sessionCancellationToken);

                        senderTask ??= trainPathSender.ExecuteAsync(sessionCancellationToken);
                    }

                    // Without retry time, a lost connection has to stop the service instead of being ignored.
                    if (receiverTask?.IsFaulted == true)
                    {
                        await receiverTask;
                    }

                    // Waiting on the tasks would spin or block, they can complete early or run until the session ends.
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

        var receiverSettings = config.GetRequiredSettings<TrainPathReceiverSettings>(
            TrainPathReceiverSettings.SectionName);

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
                host: host,
                port: port,
                topic: topic,
                retryTime: receiverSettings.RetryTime,
                messageType: MessageTypePaths);

            return mqttReceiver;
        }
    }

    // A train is rejected as a whole, a path with missing positions must not be sent to IVU.
    private TrainPathMessage[] GetValidMessages(TrainPathMessage?[]? messages)
    {
        var relevants = messages?.OfType<TrainPathMessage>().ToArray() ?? [];

        var invalids = relevants
            .Where(m => m.GetInvalidFields().Length > 0).ToArray();

        foreach (var invalid in invalids)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(
                    "Die Zugtrassen-Nachricht enthält ungültige Felder ({fields}): {message}",
                    string.Join(
                        separator: ", ",
                        value: invalid.GetInvalidFields()),
                    invalid);
            }
        }

        // Without train ID an invalid position cannot be assigned, so any train could be incomplete.
        if (invalids.Any(m => m.ZugId <= 0))
        {
            logger.LogWarning(
                "Mindestens eine Position ist keinem Zug zuzuordnen, die gesamte Nachricht wird verworfen.");

            return [];
        }

        var invalidIds = invalids
            .Select(m => m.ZugId).ToHashSet();

        var result = relevants
            .Where(m => !invalidIds.Contains(m.ZugId)).ToArray();

        return result;
    }

    private async Task ImportInitialPathesAsync(EBuEfSession session, SessionId sessionId,
        TrainPathSenderSettings senderSettings)
    {
        logger.LogInformation(
            "Die initialen Zugtrassen werden importiert.");

        var trainRuns = await databaseConnector.GetTrainRunsSessionAsync(
            weekday: session.Wochentag,
            preferPrognosis: senderSettings.PreferPrognosis);

        if (trainRuns.AnyItem())
        {
            trainPathSender.Add(
                trainRuns: trainRuns);

            importedSession = sessionId;
        }
        else
        {
            logger.LogInformation(
                "In der Datenbank sind keine Züge eingetragen.");
        }
    }

    private void InitializePathSender()
    {
        logger.LogInformation(
            "Der Trassen-Sender von EBuEf2IVUPath wird gestartet.");

        var settings = config.GetRequiredSettings<TrainPathSenderSettings>(TrainPathSenderSettings.SectionName);

        var ignoreTrainTypes = settings.IgnoreTrainTypes?.Split(
            separator: TrainPathSenderSettings.SettingsSeparator,
            options: StringSplitOptions.RemoveEmptyEntries);

        var host = settings.GetIVUAppServerHost();
        var port = settings.GetIVUAppServerPort();
        var isHttps = settings.IsIVUAppServerHttps();

        trainPathSender.Initialize(
            host: host,
            port: port,
            isHttps: isHttps,
            username: settings.GetIVUAppServerUser(),
            password: settings.GetIVUAppServerPassword(),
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
            logRequests: settings.LogRequests);
    }

    private void OnMessageReceived(object? sender, MessageReceivedArgs e)
    {
        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug(
                "Zugtrassen-Nachricht empfangen: {content}",
                e.Content);
        }

        try
        {
            var received = JsonConvert.DeserializeObject<TrainPathMessage?[]>(e.Content);
            var messages = GetValidMessages(received);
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

    private async Task SendInitialPathesAsync()
    {
        var session = ebuefSession;

        if (session == default)
        {
            logger.LogWarning(
                "Das initiale Sitzungsupdate wurde bisher nicht empfangen. " +
                "Daher können keine Zugtrassen importiert werden.");

            return;
        }

        var sessionId = new SessionId(
            SessionKey: session.SessionKey,
            IVUDatum: session.IVUDatum,
            Wochentag: session.Wochentag);

        var isNewSession = importedSession != sessionId;

        var senderSettings = config.GetRequiredSettings<TrainPathSenderSettings>(
            TrainPathSenderSettings.SectionName);

        if (isNewSession)
        {
            // The locations can change between sessions, so they are reloaded for every import.
            var locationShortnames = await GetLocationShortnamesAsync(senderSettings);

            trainPathSender.SetLocationShortnames(locationShortnames);
        }

        // The sender needs the current session before any train run of this session is added.
        trainPathSender.SetSession(
            ivuDatum: session.IVUDatum,
            sessionKey: session.SessionKey);

        if (isNewSession)
        {
            await ImportInitialPathesAsync(
                session: session,
                sessionId: sessionId,
                senderSettings: senderSettings);
        }
    }

    #endregion Private Methods
}
