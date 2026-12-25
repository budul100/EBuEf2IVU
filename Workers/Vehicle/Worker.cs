using System;
using System.Text.RegularExpressions;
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

namespace EBuEf2IVU.Workers.Vehicle;

public class Worker
    : Base.Worker
{
    #region Private Fields

    private const string MessageTypePositions = "Echtzeit-Positionen";

    private static readonly SemaphoreSlim initializationSemaphore = new(
        initialCount: 1,
        maxCount: 1);

    private readonly IMessage2LegConverter messageConverter;
    private readonly IMQTTReceiver mqttReceiver;
    private readonly IMulticastReceiver multicastReceiver;
    private readonly IRealtimeSender realtimeSender;

    private SessionId? allocatedSession;
    private bool ignorePrognosis;

    #endregion Private Fields

    #region Public Constructors

    public Worker(IConfiguration config, IStateHandler sessionStateHandler, IDatabaseConnector databaseConnector,
        IMulticastReceiver multicastReceiver, IMQTTReceiver mqttReceiver, IMessage2LegConverter messageConverter,
        IRealtimeSender realtimeSender, ILogger<Worker> logger)
        : base(config: config, sessionStateHandler: sessionStateHandler, databaseConnector: databaseConnector,
              logger: logger)
    {
        this.multicastReceiver = multicastReceiver;
        this.multicastReceiver.MessageReceivedEvent += OnMessageReceived;

        this.mqttReceiver = mqttReceiver;
        this.mqttReceiver.MessageReceivedEvent += OnMessageReceived;

        this.messageConverter = messageConverter;
        this.realtimeSender = realtimeSender;
    }

    #endregion Public Constructors

    #region Public Methods

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Since .NET 10 ExecuteAsync runs in the background, the sender must be ready before any event arrives.
        InitializeRealtimeSender();

        return base.StartAsync(cancellationToken);
    }

    #endregion Public Methods

    #region Protected Methods

    protected override async Task HandleSessionStateAsync(StateType stateType)
    {
        if (IsSessionReset(stateType))
        {
            allocatedSession = default;
        }

        if (stateType == StateType.InPreparation || stateType == StateType.IsRunning)
        {
            await InitializeSessionAsync();

            await initializationSemaphore.WaitAsync();

            try
            {
                if (ebuefSession != default)
                {
                    // The sender needs the current session before any message of this session is added.
                    realtimeSender.SetSession(
                        ivuDatum: ebuefSession.IVUDatum,
                        sessionStart: ebuefSession.SessionStart);
                }

                await SendInitialAllocationsAsync();
            }
            finally
            {
                initializationSemaphore.Release();
            }
        }
    }

    protected override async Task RunWorkerAsync(CancellationToken workerCancellationToken)
    {
        var positionReceiver = GetPositionReceiver();

        while (!workerCancellationToken.IsCancellationRequested)
        {
            _ = ApplySessionStateAsync(sessionStateHandler.StateType);

            var sessionCancellationToken = GetSessionCancellationToken(
                workerCancellationToken: workerCancellationToken);

            var receiverTask = positionReceiver.ExecuteAsync(
                cancellationToken: sessionCancellationToken);
            var senderTask = default(Task);

            while (!sessionCancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (ebuefSession != default
                        && (sessionStateHandler.StateType == StateType.InPreparation
                        || sessionStateHandler.StateType == StateType.IsRunning))
                    {
                        senderTask ??= realtimeSender.ExecuteAsync(sessionCancellationToken);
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

            allocatedSession = default;

            logger.LogInformation(
                "EBuEf2IVUVehicle wird gestoppt.");
        }
    }

    #endregion Protected Methods

    #region Private Methods

    private IMessageReceiver GetPositionReceiver()
    {
        logger.LogInformation(
            "Der Nachrichten-Empfänger von EBuEf2IVUVehicle wird gestartet.");

        var receiverSettings = config.GetRequiredSettings<PositionsReceiverSettings>(
            PositionsReceiverSettings.SectionName);

        var useMulticast = receiverSettings.UseMulticast(PositionsReceiverSettings.EnvironmentFormat);

        if (useMulticast)
        {
            var host = receiverSettings.GetMCHost(PositionsReceiverSettings.EnvironmentMCHost);
            var port = receiverSettings.GetMCPort(
                variableName: PositionsReceiverSettings.EnvironmentMCPort,
                defaultPort: PositionsReceiverSettings.MulticastPortDefault);

            multicastReceiver.Initialize(
                host: host,
                port: port,
                retryTime: receiverSettings.RetryTime,
                messageType: MessageTypePositions);

            return multicastReceiver;
        }
        else
        {
            var host = receiverSettings.GetMQTTHost(PositionsReceiverSettings.EnvironmentMQTTHost);
            var port = receiverSettings.GetMQTTPort(PositionsReceiverSettings.EnvironmentMQTTPort);
            var topic = receiverSettings.GetMQTTTopic(PositionsReceiverSettings.EnvironmentMQTTTopic);

            mqttReceiver.Initialize(
                host: host,
                port: port,
                topic: topic,
                retryTime: receiverSettings.RetryTime,
                messageType: MessageTypePositions);

            return mqttReceiver;
        }
    }

    private void InitializeRealtimeSender()
    {
        logger.LogInformation(
            "Der Ist-Daten-Sender von EBuEf2IVUVehicle wird gestartet.");

        var settings = config.GetRequiredSettings<RealtimeSenderSettings>(
            RealtimeSenderSettings.SectionName);

        ignorePrognosis = settings.IgnorePrognosis;

        realtimeSender.Initialize(settings);
    }

    // Never faults, so it may be started without awaiting it.
    private async Task HandleMessageAsync(string content)
    {
        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug(
                "Positions-Nachricht empfangen: {content}",
                content);
        }

        try
        {
            var message = JsonConvert.DeserializeObject<RealTimeMessage>(content);

            if (string.IsNullOrWhiteSpace(message?.Zugnummer))
            {
                logger.LogDebug("In der Nachricht ist keine Zugnummer enthalten und wird daher verworfen.");
            }
            else if (ignorePrognosis
                && message.Modus == MessageType.Prognose)
            {
                logger.LogDebug("In der Nachricht enthält eine Prognose, diese wird laut aktueller Einstellung verworfen.");
            }
            else if (message.GetInvalidFields() is { Length: > 0 } invalidFields)
            {
                if (logger.IsEnabled(LogLevel.Warning))
                {
                    logger.LogWarning(
                        "Die Positions-Nachricht enthält ungültige Felder ({fields}) und wird verworfen: {message}",
                        string.Join(
                            separator: ", ",
                            value: invalidFields),
                        message);
                }
            }
            else
            {
                var trainLeg = messageConverter.Convert(
                    message: message);

                if (trainLeg != default)
                {
                    realtimeSender.Add(
                        trainLeg: trainLeg);

                    if (!trainLeg.IstPrognose)
                    {
                        await databaseConnector.AddRealtimeAsync(
                            leg: trainLeg);
                    }
                }
                else
                {
                    logger.LogDebug(
                        "Zur Positions-Nachricht konnte in der aktuellen Sitzung keine Fahrt gefunden werden.");
                }
            }
        }
        catch (RegexMatchTimeoutException timeoutException)
        {
            logger.LogError(
                exception: timeoutException,
                message: "Zeitüberschreitung beim Prüfen eines Mapping-Musters für die Nachricht: {content}",
                content);
        }
        catch (JsonReaderException readerException)
        {
            logger.LogError(
                readerException,
                "Die Nachricht kann nicht gelesen werden: {message}",
                readerException.Message);
        }
        catch (JsonSerializationException serializationException)
        {
            logger.LogError(
                serializationException,
                "Die Nachricht kann nicht in eine Echtzeitmeldung umgeformt werden: {message}",
                serializationException.Message);
        }
        catch (OperationCanceledException)
        { }
        catch (Exception exception)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(
                    exception,
                    "Fehler beim Verarbeiten der Positions-Nachricht: {message}",
                    exception.Message);
            }
        }
    }

    private void OnMessageReceived(object? sender, MessageReceivedArgs e)
    {
        // Not awaited, the task handles all exceptions itself.
        _ = HandleMessageAsync(e.Content);
    }

    private async Task SendInitialAllocationsAsync()
    {
        var session = ebuefSession;

        if (session == default)
        {
            logger.LogWarning(
                "Das initiale Sitzungsupdate wurde bisher nicht empfangen. " +
                "Daher kann keine Fahrzeug-Grundaufstellung gesendet werden.");

            return;
        }

        var sessionId = new SessionId(
            SessionKey: session.SessionKey,
            IVUDatum: session.IVUDatum,
            Wochentag: session.Wochentag);

        if (allocatedSession != sessionId)
        {
            logger.LogDebug(
                "Die initiale Fahrzeug-Grundaufstellung wird gesendet.");

            var allocations = await databaseConnector.GetVehicleAllocationsAsync();

            if (allocations.AnyItem())
            {
                realtimeSender.Add(allocations);

                allocatedSession = sessionId;
            }
            else
            {
                logger.LogInformation(
                    "In der Grundaufstellung sind keine Fahrzeuge eingetragen.");
            }
        }
    }

    #endregion Private Methods
}
