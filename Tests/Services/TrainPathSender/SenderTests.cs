using System;
using System.IO;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Services.TrainPathSender;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using EBuEf2IVU.Shareds.TestsBase;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using TrainPathImportService110;

namespace EBuEf2IVU.TrainPathSenderTests;

public class SenderTests
    : Base, IDisposable
{
    #region Private Fields

    private const string MessagesPath = "../../../Messages.json";
    private const string SettingsPath = "../../../Tests.xml";

    private readonly IConfigurationRoot config;
    private readonly NullLoggerFactory loggerFactory;
    private readonly Sender sender;

    #endregion Private Fields

    #region Public Constructors

    public SenderTests()
    {
        var configBuilder = new ConfigurationBuilder();
        configBuilder.AddXmlFile(
            path: Path.GetFullPath(SettingsPath),
            optional: false,
            reloadOnChange: false);

        config = configBuilder.Build();

        loggerFactory = new NullLoggerFactory();
        var logger = loggerFactory.CreateLogger<Sender>();

        var senderSettings = config
            .GetSection(TrainPathSenderSettings.SectionName)
            .Get<TrainPathSenderSettings>();

        var ignoreTrainTypes = senderSettings.IgnoreTrainTypes?.Split(
            separator: TrainPathSenderSettings.SettingsSeparator,
            options: StringSplitOptions.RemoveEmptyEntries);

        sender = new Sender(logger);

        sender.Initialize(
            host: senderSettings.Host,
            port: senderSettings.Port ?? 0,
            isHttps: senderSettings.IsHttps ?? false,
            username: senderSettings.Username,
            password: senderSettings.Password,
            path: senderSettings.Path,
            retryTime: senderSettings.RetryTime,
            timeoutInSecs: default,
            infrastructureManager: senderSettings.InfrastructureManager,
            orderingTransportationCompany: senderSettings.OrderingTransportationCompany,
            stoppingReasonStop: senderSettings.StoppingReasonStop,
            stoppingReasonPass: senderSettings.StoppingReasonPass,
            trainPathStateRun: senderSettings.TrainPathStateRun,
            trainPathStateAltered: senderSettings.TrainPathStateAltered,
            trainPathStateCancelled: senderSettings.TrainPathStateCancelled,
            importProfile: senderSettings.ImportProfile,
            ignoreTrainTypes: ignoreTrainTypes,
            locationShortnames: default,
            logRequests: senderSettings.LogRequests);
    }

    #endregion Public Constructors

    #region Public Methods

    [Fact]
    public void Deserialize_MessagesFile_ReturnsMessages()
    {
        var content = File.ReadAllText(MessagesPath);
        var messages = JsonConvert.DeserializeObject<TrainPathMessage[]>(content);

        Assert.NotEmpty(messages);
    }

    public void Dispose()
    {
        loggerFactory?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task ExecuteAsync_ChannelThrowsCommunicationException_ThrowsCommunicationException()
    {
        var channelMock = new Mock<TrainPathImportWebFacadeChannel>();

        channelMock
            .Setup(c => c.importTrainPathsAsync(It.IsAny<importTrainPathsRequest>()))
            .ThrowsAsync(new CommunicationException("No server available."));

        sender.SetChannelProvider(() => channelMock.Object);
        sender.Add([GetTrainRun()]);

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionKey: "SESSION",
            cancellationToken: cancellationTokenSource.Token);

        await Assert.ThrowsAsync<CommunicationException>(() => task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken));

        await cancellationTokenSource.CancelAsync();
    }

    [Fact]
    public async Task ExecuteAsync_TrainRuns_SendsRequestWithTrainPaths()
    {
        var sentRequest = default(importTrainPathsRequest);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var channelMock = new Mock<TrainPathImportWebFacadeChannel>();

        channelMock
            .Setup(c => c.importTrainPathsAsync(It.IsAny<importTrainPathsRequest>()))
            .Callback<importTrainPathsRequest>(r =>
            {
                sentRequest = r;
                sent.TrySetResult();
            })
            .ReturnsAsync(new importTrainPathsResponse(new TrainPathImportResponse { protocolTransactionId = 42 }));

        sender.SetChannelProvider(() => channelMock.Object);

        sender.Add([GetTrainRun()]);

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionKey: "SESSION",
            cancellationToken: cancellationTokenSource.Token);

        await sent.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        await cancellationTokenSource.CancelAsync();

        await task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        var request = sentRequest.trainPathImportRequest;
        var trainPath = Assert.Single(request.trainPaths);

        Assert.Equal("12345", trainPath.infrastructureManagerTrainPathId);
        Assert.Equal("1_SESSION", trainPath.trainPathKey.trainPathId);
        Assert.Equal(2, request.stopPoints.Length);

        channelMock.Verify(c => c.Dispose(), Moq.Times.Once);
    }

    #endregion Public Methods

    #region Private Methods

    private static TrainRun GetTrainRun()
    {
        var result = new TrainRun
        {
            Positions =
            [
                new TrainPosition
                {
                    Abfahrt = new DateTime(2024, 01, 11, 10, 0, 0),
                    Betriebsstelle = "AAA",
                    Gleis = "1",
                },
                new TrainPosition
                {
                    Ankunft = new DateTime(2024, 01, 11, 10, 30, 0),
                    Betriebsstelle = "BBB",
                    Gleis = "2",
                },
            ],
            ZugId = 1,
            Zugnummer = 12345,
        };

        return result;
    }

    #endregion Private Methods
}
