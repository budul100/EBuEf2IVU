using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.EventsArgs;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using MQTTnet;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using StringExtensions;

namespace EBuEf2IVU.Services.MQTTReceiver;

public class Receiver
    : IMQTTReceiver, IDisposable
{
    #region Private Fields

    private readonly ILogger<Receiver> logger;
    private readonly IMqttClient mqttClient;
    private readonly MqttClientFactory mqttFactory;

    private string? address;
    private bool isDisposed;
    private string? messageType;
    private MqttClientOptions? mqttClientOptions;
    private Task? receiverTask;
    private AsyncRetryPolicy retryPolicy = Policy.Handle<Exception>().RetryAsync(0);
    private string? topic;

    #endregion Private Fields

    #region Public Constructors

    public Receiver(ILogger<Receiver> logger)
    {
        this.logger = logger;

        mqttFactory = new MqttClientFactory();

        mqttClient = mqttFactory.CreateMqttClient();
        mqttClient.ApplicationMessageReceivedAsync += e => Task.Run(() => SendMessageReceived(e.ApplicationMessage));
    }

    #endregion Public Constructors

    #region Public Events

    public event EventHandler<MessageReceivedArgs>? MessageReceivedEvent;

    #endregion Public Events

    #region Public Methods

    public void Dispose()
    {
        Dispose(
            isDisposing: true);

        GC.SuppressFinalize(
            obj: this);
    }

    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (receiverTask == default)
        {
            cancellationToken.Register(StopTask);

            receiverTask = retryPolicy.ExecuteAsync(
                action: RunReceiverAsync,
                cancellationToken: cancellationToken);
        }

        return receiverTask;
    }

    public void Initialize(string? host, int? port, string? topic, int? retryTime, string messageType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);

        this.topic = topic;
        this.messageType = messageType;

        address = port.HasValue
            ? $"{host}:{port}"
            : host;

        mqttClientOptions = new MqttClientOptionsBuilder()
            .WithTcpServer(
                host: host,
                port: port).Build();

        if (retryTime.HasValue)
        {
            retryPolicy = Policy
                .Handle<Exception>()
                .WaitAndRetryForeverAsync(
                    sleepDurationProvider: _ => TimeSpan.FromSeconds(retryTime.Value),
                    onRetry: OnRetry);
        }
        else
        {
            retryPolicy = Policy
                .Handle<Exception>()
                .RetryAsync(0);
        }
    }

    #endregion Public Methods

    #region Protected Methods

    protected virtual void Dispose(bool isDisposing)
    {
        if (!isDisposed)
        {
            // Set first, disposing the client may wake up a running receiver.
            isDisposed = true;

            if (isDisposing)
            {
                StopTask();

                mqttClient.Dispose();
            }
        }
    }

    #endregion Protected Methods

    #region Private Methods

    private void OnRetry(Exception exception, TimeSpan reconnection)
    {
        while (exception.InnerException != default)
        {
            exception = exception.InnerException;
        }

        if (exception.GetType() != typeof(OperationCanceledException))
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(
                    exception,
                    "Fehler beim MQTT-Empfänger {address} (topic {topic}). {message}\r\n" +
                    "Die Verbindung wird in {reconnection} Sekunden wieder versucht.",
                    address,
                    topic,
                    exception.Message,
                    reconnection.TotalSeconds);
            }
        }

        if (Debugger.IsAttached)
        {
            Debugger.Break();
        }
    }

    // Runs until the connection is lost or the receiver is cancelled. A lost connection is thrown
    // as an exception, so that the retry policy connects and subscribes again.
    private async Task RunReceiverAsync(CancellationToken cancellationToken)
    {
        if (isDisposed)
        {
            return;
        }

        var disconnection = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Func<MqttClientDisconnectedEventArgs, Task> onDisconnected = e =>
        {
            disconnection.TrySetResult(e.Exception);

            return Task.CompletedTask;
        };

        // Attached before connecting, so that no disconnection can get lost.
        mqttClient.DisconnectedAsync += onDisconnected;

        try
        {
            // The client stays connected across sessions, a second connect would fail forever.
            if (!mqttClient.IsConnected)
            {
                await mqttClient.ConnectAsync(
                    options: mqttClientOptions,
                    cancellationToken: cancellationToken);
            }

            var mqttSubscribeOptions = mqttFactory.CreateSubscribeOptionsBuilder()
                .WithTopicFilter(f => f.WithTopic(topic))
                .Build();

            await mqttClient.SubscribeAsync(
                options: mqttSubscribeOptions,
                cancellationToken: cancellationToken);

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(
                    "Der MQTT-Empfänger hat {address} (topic {topic}) für Nachrichten vom Typ {type} abonniert.",
                    address,
                    topic,
                    messageType);
            }

            var exception = await disconnection.Task.WaitAsync(cancellationToken);

            // Without retry time, the retry policy does not log anything.
            logger.LogWarning(
                exception,
                "Die Verbindung zum MQTT-Broker {address} wurde unterbrochen.",
                address);

            throw new IOException(
                message: $"The connection to the MQTT broker {address} has been lost.",
                innerException: exception);
        }
        finally
        {
            mqttClient.DisconnectedAsync -= onDisconnected;
        }
    }

    private void SendMessageReceived(MqttApplicationMessage? message)
    {
        var content = message?.ConvertPayloadToString();

        if (!content.IsEmpty())
        {
            MessageReceivedEvent?.Invoke(
                sender: this,
                e: new MessageReceivedArgs(content));
        }
    }

    private void StopTask()
    {
        receiverTask = default;
    }

    #endregion Private Methods
}
