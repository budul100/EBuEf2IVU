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
using EBuEf2IVU.Services.TrainPathSender.Converters;
using EBuEf2IVU.Services.TrainPathSender.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EnumerableExtensions;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using TrainPathImportService110;

namespace EBuEf2IVU.Services.TrainPathSender;

public class Sender(ILogger<Sender> logger)
    : ITrainPathSender
{
    #region Private Fields

    private static readonly TimeSpan idleDelay = TimeSpan.FromMilliseconds(10);

    private readonly ConcurrentQueue<IEnumerable<TrainRun>> importsQueue = new();

    private Func<TrainPathImportWebFacadeChannel>? channelProvider;
    private TrainRun2ImportPaths? converter;
    private IEnumerable<string>? ignoreTrainTypes;
    private bool logRequests;
    private AsyncRetryPolicy retryPolicy = Policy.Handle<Exception>().RetryAsync(0);
    private Task? senderTask;
    private (DateTime IVUDatum, string? SessionKey)? session;
    private int? timeoutInSecs;

    #endregion Private Fields

    #region Private Properties

    private TrainRun2ImportPaths Converter => converter
        ?? throw new InvalidOperationException("The sender has not been initialized.");

    #endregion Private Properties

    #region Public Methods

    public void Add(IEnumerable<TrainRun> trainRuns)
    {
        var filtereds = trainRuns
            .Where(r => r != default
                && (ignoreTrainTypes?.Contains(r.Zuggattung) != true)).ToArray();

        if (filtereds.AnyItem())
        {
            importsQueue.Enqueue(filtereds);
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

    public void Initialize(string? host, int port, bool isHttps, string? username, string? password, string? path,
        int? retryTime, int? timeoutInSecs, string? infrastructureManager, string? orderingTransportationCompany,
        string? stoppingReasonStop, string? stoppingReasonPass, string? trainPathStateRun, string? trainPathStateAltered,
        string? trainPathStateCancelled, string? importProfile, IEnumerable<string>? ignoreTrainTypes,
        bool logRequests)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrEmpty(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        this.ignoreTrainTypes = ignoreTrainTypes;
        this.logRequests = logRequests;
        this.timeoutInSecs = timeoutInSecs;

        converter = new TrainRun2ImportPaths(
            infrastructureManager: infrastructureManager,
            orderingTransportationCompany: orderingTransportationCompany,
            stoppingReasonStop: stoppingReasonStop,
            stoppingReasonPass: stoppingReasonPass,
            trainPathStateRun: trainPathStateRun.GetTrainPathState(),
            trainPathStateAltered: trainPathStateAltered.GetTrainPathState(),
            trainPathStateCancelled: trainPathStateCancelled.GetTrainPathState(),
            importProfile: importProfile);

        var endpoint = new WcfEndpoint(
            host: host,
            port: port,
            path: path,
            isHttps: isHttps);

        var configuration = new WcfConfiguration
        {
            IgnoreCertificateErrors = true
        };

        var channelFactory = new Factory<TrainPathImportWebFacadeChannel>(
            endpoint: endpoint,
            userName: username,
            password: password,
            configuration: configuration);

        channelProvider = channelFactory.Get;

        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug(
                "Zugtrassen werden gesendet an {host}:{port}/{path}.",
                host,
                port,
                path);
        }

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

    public void SetLocationShortnames(IEnumerable<string>? locationShortnames)
    {
        Converter.SetLocationShortnames(locationShortnames);
    }

    public void SetSession(DateTime ivuDatum, string? sessionKey)
    {
        var newSession = (ivuDatum, sessionKey);

        if (session != newSession)
        {
            // Queued train runs of a previous session are obsolete.
            if (session.HasValue)
            {
                importsQueue.Clear();
            }

            Converter.Initialize(
                ivuDatum: ivuDatum,
                sessionKey: sessionKey);

            session = newSession;
        }
    }

    #endregion Public Methods

    #region Internal Methods

    // Allows tests to replace the WCF channel by a mock, the production code uses the channel factory.
    internal void SetChannelProvider(Func<TrainPathImportWebFacadeChannel> provider)
    {
        channelProvider = provider;
    }

    #endregion Internal Methods

    #region Private Methods

    private void OnRetry(Exception exception, TimeSpan reconnection)
    {
        while (exception.InnerException != default)
        {
            exception = exception.InnerException;
        }

        if (logger.IsEnabled(LogLevel.Error))
        {
            logger.LogError(
                exception,
                "Fehler beim Senden der Trassendaten an IVU.rail: {message}\r\n" +
                "Die Verbindung wird in {reconnection} Sekunden wieder versucht.",
                exception.Message,
                reconnection.TotalSeconds);
        }

        if (Debugger.IsAttached)
        {
            Debugger.Break();
        }
    }

    private async Task RunSenderAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (session.HasValue && !importsQueue.IsEmpty)
            {
                var currentPaths = importsQueue.TryPeek(out var currentImport)
                    ? Converter.Convert(currentImport)
                    : default;

                if (currentPaths != default)
                {
                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        if (logRequests)
                        {
                            var trainPaths = currentPaths.trainPathImportRequest.trainPaths.Serialize();

                            logger.LogDebug(
                                "Es werden die folgenden Trassen an IVU.rail gesendet: {trainPaths}",
                                trainPaths);
                        }
                        else
                        {
                            logger.LogDebug(
                                "Es werden {Trassenzahl} Trassen an IVU.rail gesendet.",
                                currentPaths.trainPathImportRequest.trainPaths.Length);
                        }
                    }

                    var provider = channelProvider
                        ?? throw new InvalidOperationException("The sender has not been initialized.");

                    using var channel = provider();

                    if (timeoutInSecs.HasValue)
                    {
                        channel.OperationTimeout = new TimeSpan(
                            hours: 0,
                            minutes: 0,
                            seconds: timeoutInSecs.Value);
                    }

                    var response = await channel.importTrainPathsAsync(currentPaths);

                    if (response.trainPathImportResponse != default && logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.LogDebug(
                            "Trassen wurden mit folgender ID an IVU.rail gesendet: {id}.",
                            response.trainPathImportResponse.protocolTransactionId);
                    }
                }

                importsQueue.TryDequeue(out _);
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
        session = default;

        importsQueue.Clear();
    }

    #endregion Private Methods
}
