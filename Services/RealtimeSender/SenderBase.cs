using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Services.RealtimeSender.Converters;
using EBuEf2IVU.Services.RealtimeSender.Models;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using EnumerableExtensions;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;

namespace EBuEf2IVU.Services.RealtimeSender;

public abstract class SenderBase(ILogger logger)
    : IRealtimeSender
{
    #region Private Fields

    private static readonly TimeSpan idleDelay = TimeSpan.FromMilliseconds(10);

    private readonly ILogger logger = logger;
    private readonly ConcurrentQueue<RealtimeInfo> messagesQueue = new();

    private Message2RealtimeInfo? converter;
    private AsyncRetryPolicy retryPolicy = Policy.Handle<Exception>().RetryAsync(0);
    private Task? senderTask;

    #endregion Private Fields

    #region Private Properties

    private Message2RealtimeInfo Converter => converter
        ?? throw new InvalidOperationException("The sender has not been initialized.");

    #endregion Private Properties

    #region Public Methods

    public void Add(IEnumerable<VehicleAllocation> trainAllocations)
    {
        foreach (var allocation in trainAllocations)
        {
            var message = Converter.Convert(
                allocation: allocation);

            if (message != default)
            {
                messagesQueue.Enqueue(message);
            }
        }
    }

    public void Add(TrainLeg? trainLeg)
    {
        if (trainLeg != default)
        {
            var message = Converter.Convert(
                leg: trainLeg);

            if (message != default)
            {
                messagesQueue.Enqueue(message);
            }
        }
    }

    public Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (senderTask == default)
        {
            cancellationToken.Register(StopTask);

            senderTask = retryPolicy.ExecuteAsync(
                action: RunSenderAsync,
                cancellationToken: cancellationToken);
        }

        return senderTask;
    }

    public void Initialize(RealtimeSenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Division);

        converter = new Message2RealtimeInfo(
            logger: logger,
            division: settings.Division);

        InitializeTransport(settings);

        if (settings.RetryTime.HasValue)
        {
            retryPolicy = Policy
                .Handle<Exception>()
                .WaitAndRetryForeverAsync(
                    sleepDurationProvider: _ => TimeSpan.FromSeconds(settings.RetryTime.Value),
                    onRetry: OnRetry);
        }
        else
        {
            retryPolicy = Policy
                .Handle<Exception>()
                .RetryAsync(0);
        }
    }

    public void SetSession(DateTime ivuDatum, TimeSpan sessionStart)
    {
        Converter.Initialize(
            ivuDatum: ivuDatum,
            sessionStart: sessionStart);
    }

    #endregion Public Methods

    #region Private Protected Methods

    private protected abstract void InitializeTransport(RealtimeSenderSettings settings);

    private protected abstract Task<IEnumerable<ImportError>?> SendAsync(RealtimeInfo info);

    #endregion Private Protected Methods

    #region Private Methods

    private void OnRetry(Exception exception, TimeSpan reconnection)
    {
        while (exception.InnerException != default)
        {
            exception = exception.InnerException;
        }

        logger.LogError(
            exception,
            "Fehler beim Senden der Ist-Zeiten an IVU.rail: {message}\r\n" +
            "Die Verbindung wird in {reconnection} Sekunden wieder versucht.",
            exception.Message,
            reconnection.TotalSeconds);

        if (Debugger.IsAttached)
        {
            Debugger.Break();
        }
    }

    private async Task RunSenderAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (messagesQueue.TryPeek(out var currentMessage))
            {
                var errors = await SendAsync(currentMessage);
                var relevants = errors?
                    .Where(e => e.Code != 0).ToArray();

                var decoder = currentMessage.Vehicles.Count > 0
                    ? currentMessage.Vehicles[0]
                    : default;

                if (relevants?.Length > 0)
                {
                    if (logger.IsEnabled(LogLevel.Error))
                    {
                        logger.LogError(
                            "Fehlermeldung zur Ist-Zeit-Nachricht von IVU.rail empfangen " +
                            "(Zug: {trainNumber}, Betriebsstelle: {location}, Decoder: {decoder}): {message}.",
                            currentMessage.TripNumber,
                            currentMessage.StopArea,
                            decoder,
                            relevants.Select(e => e.Message).Merge());
                    }
                }
                else if (logger.IsEnabled(LogLevel.Debug))
                {

                    logger.LogDebug(
                        "Ist-Zeit-Nachricht wurde erfolgreich an IVU.rail gesendet " +
                        "(Zug: {trainNumber}, Betriebsstelle: {location}, Decoder: {decoder}).",
                        currentMessage.TripNumber,
                        currentMessage.StopArea,
                        decoder);
                }

                messagesQueue.TryDequeue(out _);
            }
            else
            {
                // Wait for new messages instead of spinning on the queue
                try
                {
                    await Task.Delay(
                        delay: idleDelay,
                        cancellationToken: cancellationToken);
                }
                catch (OperationCanceledException)
                { }
            }
        }
    }

    private void StopTask()
    {
        senderTask = default;

        messagesQueue.Clear();
    }

    #endregion Private Methods
}
