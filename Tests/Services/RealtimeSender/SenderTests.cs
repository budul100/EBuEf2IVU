using System;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Services.RealtimeSender;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.Models;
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
        var loggerMock = GetLoggerMock<Sender>();

        var channelMock = new Mock<RealTimeInformationImportFacadeChannel>();

        channelMock
            .Setup(c => c.importRealTimeInfoAsync(It.IsAny<importRealTimeInfo>()))
            .ThrowsAsync(new CommunicationException("No server available."));

        var sender = CreateSender(loggerMock, channelMock);

        using var cancellationTokenSource = new CancellationTokenSource();

        var task = sender.ExecuteAsync(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionStart: TimeSpan.FromHours(10),
            cancellationToken: cancellationTokenSource.Token);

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

        var loggerMock = GetLoggerMock<Sender>(() => errorLogged.TrySetResult());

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

        var task = sender.ExecuteAsync(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionStart: TimeSpan.FromHours(10),
            cancellationToken: cancellationTokenSource.Token);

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
    public async Task ExecuteAsync_TrainLeg_SendsRealtimeInfoToChannel()
    {
        var sentRequest = default(importRealTimeInfo);
        var errorLogged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var loggerMock = GetLoggerMock<Sender>(() => errorLogged.TrySetResult());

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

        var task = sender.ExecuteAsync(
            ivuDatum: new DateTime(2024, 01, 11),
            sessionStart: TimeSpan.FromHours(10),
            cancellationToken: cancellationTokenSource.Token);

        sender.Add(GetTrainLeg());

        await Task.WhenAny(sent.Task, errorLogged.Task).WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(sent.Task.IsCompletedSuccessfully, "The message was not sent, the conversion probably failed.");

        await cancellationTokenSource.CancelAsync();

        await task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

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

    private static Sender CreateSender(Mock<ILogger<Sender>> loggerMock,
        Mock<RealTimeInformationImportFacadeChannel> channelMock)
    {
        var result = new Sender(loggerMock.Object);

        result.Initialize(
            host: "localhost",
            port: 80,
            isHttps: false,
            username: "user",
            password: "password",
            path: "intf.realtime.standardimport.impl/RealtimeImportWebFacadeBean",
            division: "DIV",
            retryTime: default);

        result.SetChannelProvider(() => channelMock.Object);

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
