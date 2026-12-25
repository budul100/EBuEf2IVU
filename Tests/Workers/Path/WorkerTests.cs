using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.EventsArgs;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.TestsBase;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace EBuEf2IVU.PathWorkerTests;

public class WorkerTests
    : Base
{
    #region Private Fields

    private const string SettingsPath = "../../../Tests.xml";

    #endregion Private Fields

    #region Public Methods

    [Fact]
    public async Task ExecuteAsync_ReceiverFaults_StopsHost()
    {
        var stateHandlerMock = GetStateHandlerMock(StateType.IsRunning);
        var databaseConnectorMock = GetDatabaseConnectorMock();

        var failure = Task.FromException(new IOException("Connection lost."));

        var multicastReceiverMock = new Mock<IMulticastReceiver>();
        multicastReceiverMock
            .Setup(m => m.ExecuteAsync(It.IsAny<CancellationToken>()))
            .Returns(failure);
        var mqttReceiverMock = new Mock<IMQTTReceiver>();
        mqttReceiverMock
            .Setup(m => m.ExecuteAsync(It.IsAny<CancellationToken>()))
            .Returns(failure);

        var settingsPath = Path.GetFullPath(SettingsPath);

        using var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, databaseConnectorMock, stateHandlerMock, multicastReceiverMock.Object, mqttReceiverMock.Object))
            .Build();

        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lifetime.ApplicationStopping.Register(() => stopping.TrySetResult());

        var previousExitCode = Environment.ExitCode;

        try
        {
            await host.StartAsync(TestContext.Current.CancellationToken);

            await stopping.Task.WaitAsync(
                timeout: TimeSpan.FromSeconds(5),
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(1, Environment.ExitCode);

            // The host rethrows the failure of the worker when stopping.
            var exception = await Record.ExceptionAsync(() => host.StopAsync(TestContext.Current.CancellationToken));

            Assert.IsType<IOException>(exception);
        }
        finally
        {
            // The failing worker sets the exit code of the test process.
            Environment.ExitCode = previousExitCode;
        }
    }

    [Theory]
    [InlineData("\"zug_id\":\"1\",\"zugnummer\":\"5\"")]
    [InlineData("\"zugnummer\":\"5\",\"betriebsstelle\":\"XAB\"")]
    public async Task MessageReceived_InvalidPosition_AddsNoTrainRun(string invalidFields)
    {
        var trainPathSenderMock = new Mock<ITrainPathSender>();
        var multicastReceiverMock = new Mock<IMulticastReceiver>();
        var settingsPath = Path.GetFullPath(SettingsPath);

        using var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services =>
            {
                ConfigureServices(services, GetDatabaseConnectorMock(), GetStateHandlerMock(), multicastReceiverMock.Object, Mock.Of<IMQTTReceiver>());
                services.AddSingleton(trainPathSenderMock.Object);
            })
            .Build();

        await host.StartAsync(TestContext.Current.CancellationToken);

        const string validFields = "\"zug_id\":\"1\",\"zugnummer\":\"5\",\"abfahrt_soll\":\"15:00\",\"betriebsstelle\":";
        var content = $"[{{{validFields}\"XAB\"}},{{{validFields}\"XZO\"}},{{{invalidFields}}}]";
        multicastReceiverMock.Raise(m => m.MessageReceivedEvent += null, new MessageReceivedArgs(content));

        trainPathSenderMock.Verify(
            s => s.Add(It.IsAny<IEnumerable<TrainRun>>()),
            Times.Never);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void SessionChanged_RepeatedPreparation_ImportsOncePerSession()
    {
        var stateHandlerMock = GetStateHandlerMock();
        var multicastReceiver = new Mock<IMulticastReceiver>();
        var mqttReceiver = new Mock<IMQTTReceiver>();

        var eventCount = 0;

        var databaseConnectorMock = GetDatabaseConnectorMock(
            sendTrainRuns: true,
            trainRunsPlanCallback: () => eventCount++);

        var settingsPath = Path.GetFullPath(SettingsPath);

        var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, databaseConnectorMock, stateHandlerMock, multicastReceiver.Object, mqttReceiver.Object))
            .Build();

        var cancellationTokenSource = new CancellationTokenSource();

        host.StartAsync(cancellationTokenSource.Token);
        Assert.Equal(0, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.InPreparation));
        Assert.Equal(1, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.InPreparation));
        Assert.Equal(1, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsEnded));
        Assert.Equal(1, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.InPreparation));
        Assert.Equal(2, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
        Assert.Equal(2, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsPaused));
        Assert.Equal(2, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
        Assert.Equal(2, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsEnded));
        Assert.Equal(2, eventCount);

        Thread.Sleep(500);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
        Assert.Equal(3, eventCount);
    }

    [Theory]
    [InlineData("OTHER", StateType.InPreparation)]
    [InlineData("OTHER", StateType.IsRunning)]
    [InlineData("SESSION", StateType.InPreparation)]
    public async Task SessionChanged_RestartWithoutEnd_ImportsAgain(string secondSessionKey, StateType secondState)
    {
        var stateHandlerMock = GetStateHandlerMock();
        var databaseConnectorMock = GetDatabaseConnectorMock(sendTrainRuns: true);
        var trainPathSenderMock = new Mock<ITrainPathSender>();

        var session = new EBuEfSession
        {
            IVUDatum = DateTime.Today,
            SessionKey = "SESSION",
        };
        databaseConnectorMock
            .Setup(m => m.GetEBuEfSessionAsync())
            .ReturnsAsync(() => session);

        var settingsPath = Path.GetFullPath(SettingsPath);

        using var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services =>
            {
                ConfigureServices(services, databaseConnectorMock, stateHandlerMock, Mock.Of<IMulticastReceiver>(), Mock.Of<IMQTTReceiver>());
                services.AddSingleton(trainPathSenderMock.Object);
            })
            .Build();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));

        session = new EBuEfSession
        {
            IVUDatum = DateTime.Today,
            SessionKey = secondSessionKey,
        };
        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(secondState));

        trainPathSenderMock.Verify(
            s => s.Add(It.IsAny<IEnumerable<TrainRun>>()),
            Times.Exactly(2));
        trainPathSenderMock.Verify(
            s => s.SetSession(DateTime.Today, secondSessionKey),
            Times.AtLeastOnce);
        databaseConnectorMock.Verify(
            m => m.GetLocationShortnamesAsync(It.IsAny<IEnumerable<string>>()),
            Times.Exactly(2));
        trainPathSenderMock.Verify(
            s => s.SetLocationShortnames(It.IsAny<IEnumerable<string>>()),
            Times.Exactly(2));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void SessionChanged_RunningAfterPause_InitializesAgain()
    {
        var wasCalled = false;

        var stateHandlerMock = GetStateHandlerMock();
        var multicastReceiver = new Mock<IMulticastReceiver>();
        var mqttReceiver = new Mock<IMQTTReceiver>();

        var databaseConnectorMock = GetDatabaseConnectorMock(
            sessionCallback: () => wasCalled = true);

        var settingsPath = Path.GetFullPath(SettingsPath);

        var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, databaseConnectorMock, stateHandlerMock, multicastReceiver.Object, mqttReceiver.Object))
            .Build();

        var cancellationTokenSource = new CancellationTokenSource();

        host.StartAsync(cancellationTokenSource.Token);
        Assert.False(wasCalled);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
        Assert.True(wasCalled);

        wasCalled = false;

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsPaused));
        Assert.False(wasCalled);

        stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
        Assert.True(wasCalled);
    }

    #endregion Public Methods

    #region Private Methods

    private static void ConfigureServices(IServiceCollection services, Mock<IDatabaseConnector> databaseConnectorMock,
        Mock<IStateHandler> stateHandlerMock, IMulticastReceiver multicastReceiver, IMQTTReceiver mQTTReceiver)
    {
        services.AddHostedService<Workers.Path.Worker>();

        services.AddTransient<Mock<ILogger>>();
        services.AddSingleton(databaseConnectorMock.Object);
        services.AddSingleton(stateHandlerMock.Object);

        services.AddSingleton(multicastReceiver);
        services.AddSingleton(mQTTReceiver);
        services.AddSingleton<IMessage2TrainRunConverter, Services.Message2TrainRunConverter.Converter>();

        services.AddSingleton<ITrainPathSender, Services.TrainPathSender.Sender>();
    }

    #endregion Private Methods
}
