using System;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Services.RealtimeSender;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using EBuEf2IVU.Shareds.TestsBase;
using Microsoft.Extensions.Logging;
using Moq;
using RealtimeSender;

namespace EBuEf2IVU.RealtimeSenderTests;

public class SenderTests
    : Base
{
    #region Public Methods

    [Fact]
    public async Task ExecuteAsync_ChannelThrowsCommunicationException_ThrowsCommunicationException()
    {
        var loggerMock = GetLoggerMock<AppServerSender>();

        var channelMock = new Mock<RealTimeInformationImportFacadeChannel>();

        channelMock
            .Setup(c => c.importRealTimeInfoAsync(It.IsAny<importRealTimeInfo>()))
            .ThrowsAsync(new CommunicationException("No server available."));

        var sender = CreateSender(loggerMock, channelMock);

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(cancellationTokenSource.Token);

        sender.Add(GetTrainLeg());

        await Assert.ThrowsAsync<CommunicationException>(() => task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken));

        await cancellationTokenSource.CancelAsync();
    }

    [Fact]
    public async Task ExecuteAsync_ErrorResponse_LogsError()
    {
        var errorLogged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var loggerMock = GetLoggerMock<AppServerSender>(() => errorLogged.TrySetResult());

        var channelMock = new Mock<RealTimeInformationImportFacadeChannel>();

        channelMock
            .Setup(c => c.importRealTimeInfoAsync(It.IsAny<importRealTimeInfo>()))
            .Callback<importRealTimeInfo>(_ => sent.TrySetResult())
            .ReturnsAsync(new importRealTimeInfoResponse(
            [
                new ValidationErrorTO { code = 5, message = "Unknown stop area" },
            ]));

        var sender = CreateSender(loggerMock, channelMock);

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(cancellationTokenSource.Token);

        sender.Add(GetTrainLeg());

        await sent.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        await errorLogged.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        await cancellationTokenSource.CancelAsync();

        await task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(errorLogged.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task ExecuteAsync_InterfaceServer_SendsRealtimeInfoToClient()
    {
        var sent = new TaskCompletionSource<RealtimeSenderIS.importRealTimeInfoRequest>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var clientMock = new Mock<RealtimeSenderIS.RealTimeInformationImportFacade>();

        clientMock
            .Setup(c => c.importRealTimeInfoAsync(It.IsAny<RealtimeSenderIS.importRealTimeInfoRequest>()))
            .Callback<RealtimeSenderIS.importRealTimeInfoRequest>(r => sent.TrySetResult(r))
            .ReturnsAsync(new RealtimeSenderIS.importRealTimeInfoResponse([]));

        var sender = new InterfaceServerSender(GetLoggerMock<InterfaceServerSender>().Object);
        sender.Initialize(GetSettings());
        sender.SetClient(clientMock.Object);
        sender.SetSession(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionStart: TimeSpan.FromHours(10));

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(cancellationTokenSource.Token);

        sender.Add(GetTrainLeg());

        var request = await sent.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        await cancellationTokenSource.CancelAsync();

        await task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        var message = Assert.Single(request.importRealTimeInfo);

        Assert.Equal("123", message.tripNumber);
        Assert.Equal("1234", Assert.Single(message.vehicles).number);
    }

    [Fact]
    public async Task ExecuteAsync_TrainLeg_SendsRealtimeInfoToChannel()
    {
        var sentRequest = default(importRealTimeInfo);
        var errorLogged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var loggerMock = GetLoggerMock<AppServerSender>(() => errorLogged.TrySetResult());

        var channelMock = new Mock<RealTimeInformationImportFacadeChannel>();

        channelMock
            .Setup(c => c.importRealTimeInfoAsync(It.IsAny<importRealTimeInfo>()))
            .Callback<importRealTimeInfo>(r =>
            {
                sentRequest = r;
                sent.TrySetResult();
            })
            .ReturnsAsync(new importRealTimeInfoResponse([]));

        var sender = CreateSender(loggerMock, channelMock);

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(cancellationTokenSource.Token);

        sender.Add(GetTrainLeg());

        await Task.WhenAny(sent.Task, errorLogged.Task).WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(sent.Task.IsCompletedSuccessfully, "The message was not sent, the conversion probably failed.");

        await cancellationTokenSource.CancelAsync();

        await task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.NotNull(sentRequest);

        var message = Assert.Single(sentRequest.importRealTimeInfo1);

        Assert.Equal("123", message.tripNumber);
        Assert.Equal("XWF", message.stopArea);
        Assert.Equal("9", message.track);
        Assert.Equal("DIV", message.division);
        Assert.Equal("1234", Assert.Single(message.vehicles).number);
        Assert.False(errorLogged.Task.IsCompleted);

        channelMock.Verify(c => c.Dispose(), Times.Once);
    }

    #endregion Public Methods

    #region Private Methods

    private static AppServerSender CreateSender(Mock<ILogger<AppServerSender>> loggerMock,
        Mock<RealTimeInformationImportFacadeChannel> channelMock)
    {
        var result = new AppServerSender(loggerMock.Object);

        result.Initialize(GetSettings());

        result.SetSession(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionStart: TimeSpan.FromHours(10));

        result.SetChannelProvider(() => channelMock.Object);

        return result;
    }

    private static RealtimeSenderSettings GetSettings()
    {
        var result = new RealtimeSenderSettings
        {
            Division = "DIV",
            Endpoint = "http://localhost/realtime",
            Host = "localhost",
            Password = "password",
            Path = "intf.realtime.standardimport.impl/RealtimeImportWebFacadeBean",
            Port = 80,
            Username = "user",
        };

        return result;
    }

    private static TrainLeg GetTrainLeg()
    {
        var result = new TrainLeg
        {
            Fahrzeuge = ["1234"],
            IVUGleis = "9",
            IVULegTyp = LegType.Abfahrt,
            IVUNetzpunkt = "XWF",
            IVUZeit = TimeSpan.FromHours(10),
            Zugnummer = "123",
        };

        return result;
    }

    #endregion Private Methods
}
