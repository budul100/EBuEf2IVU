using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CredentialChannelFactory;
using CredentialChannelFactory.Configuration;
using CredentialChannelFactory.Endpoint;
using EBuEf2IVU.Services.RealtimeSender.Converters;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EnumerableExtensions;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using RealtimeSender;

namespace EBuEf2IVU.Services.RealtimeSender
{
    public class Sender(ILogger<Sender> logger)
        : IRealtimeSender
    {
        #region Private Fields

        private static readonly TimeSpan idleDelay = TimeSpan.FromMilliseconds(10);

        private readonly ILogger logger = logger;
        private readonly ConcurrentQueue<RealTimeInfoTO> messagesQueue = new();

        private Factory<RealTimeInformationImportFacadeChannel> channelFactory;
        private Message2RealtimeInfo converter;
        private AsyncRetryPolicy retryPolicy;
        private Task senderTask;

        #endregion Private Fields

        #region Public Methods

        public void Add(IEnumerable<VehicleAllocation> trainAllocations)
        {
            foreach (var allocation in trainAllocations)
            {
                var message = converter.Convert(
                    allocation: allocation);

                if (message != default)
                {
                    messagesQueue.Enqueue(message);
                }
            }
        }

        public void Add(TrainLeg trainLeg)
        {
            if (trainLeg != default)
            {
                var message = converter.Convert(
                    leg: trainLeg);

                if (message != default)
                {
                    messagesQueue.Enqueue(message);
                }
            }
        }

        public Task ExecuteAsync(DateTime ivuDatum, TimeSpan sessionStart, CancellationToken cancellationToken)
        {
            if (senderTask == default)
            {
                converter.Initialize(
                    ivuDatum: ivuDatum,
                    sessionStart: sessionStart);

                cancellationToken.Register(StopTask);

                senderTask = retryPolicy?.ExecuteAsync(
                    action: RunSenderAsync,
                    cancellationToken: cancellationToken);
            }

            return senderTask;
        }

        public void Initialize(string host, int port, bool isHttps, string username, string password,
            string path, string division, int? retryTime)
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                throw new ArgumentException(
                    $"\"{nameof(host)}\" darf nicht NULL oder ein Leerraumzeichen sein.",
                    nameof(host));
            }

            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException(
                    $"\"{nameof(path)}\" kann nicht NULL oder leer sein.",
                    nameof(path));
            }

            if (string.IsNullOrEmpty(username))
            {
                throw new ArgumentException(
                    $"\"{nameof(username)}\" kann nicht NULL oder leer sein.",
                    nameof(username));
            }

            if (string.IsNullOrWhiteSpace(password))
            {
                throw new ArgumentException(
                    $"\"{nameof(password)}\" darf nicht NULL oder ein Leerraumzeichen sein.",
                    nameof(password));
            }

            if (string.IsNullOrWhiteSpace(division))
            {
                throw new ArgumentException(
                    $"\"{nameof(division)}\" darf nicht NULL oder ein Leerraumzeichen sein.",
                    nameof(division));
            }

            converter = new Message2RealtimeInfo(
                logger: logger,
                division: division);

            var endpoint = new WcfEndpoint(
                host: host,
                port: port,
                path: path,
                isHttps: isHttps);

            var configuration = new WcfConfiguration
            {
                IgnoreCertificateErrors = true
            };

            channelFactory = new Factory<RealTimeInformationImportFacadeChannel>(
                endpoint: endpoint,
                userName: username,
                password: password,
                configuration: configuration);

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

        #region Private Methods

        private void OnRetry(Exception exception, TimeSpan reconnection)
        {
            while (exception.InnerException != default) exception = exception.InnerException;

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
                if (!messagesQueue.IsEmpty)
                {
                    messagesQueue.TryPeek(out var currentMessage);

                    if (currentMessage != default)
                    {
                        var importInfo = new importRealTimeInfo([currentMessage]);
                        var sender = channelFactory.Get();

                        var response = await sender.importRealTimeInfoAsync(importInfo);
                        var result = response.importRealTimeInfoResponse1?
                            .Where(r => r.code != 0).ToArray();

                        if (result?.Length > 0)
                        {
                            var messages = result.Select(r => r.message).Merge();

                            logger.LogError(
                                "Fehlermeldung zur Ist-Zeit-Nachricht von IVU.rail empfangen " +
                                "(Zug: {trainNumber}, Betriebsstelle: {location}, Decoder: {decoder}): {message}.",
                                currentMessage.tripNumber,
                                currentMessage.stopArea,
                                currentMessage.vehicles.FirstOrDefault()?.number,
                                messages);
                        }
                        else
                        {
                            logger.LogDebug(
                                "Ist-Zeit-Nachricht wurde erfolgreich an IVU.rail gesendet " +
                                "(Zug: {trainNumber}, Betriebsstelle: {location}, Decoder: {decoder}).",
                                currentMessage.tripNumber,
                                currentMessage.stopArea,
                                currentMessage.vehicles.FirstOrDefault()?.number);
                        }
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
}
