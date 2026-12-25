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

namespace EBuEf2IVU.VehicleWorkerTests;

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

    [Fact]
    public async Task MessageReceived_ActualTime_AddsRealtimeToDatabase()
    {
        var stateHandlerMock = GetStateHandlerMock();
        var multicastReceiver = new Mock<IMulticastReceiver>();
        var mqttReceiver = new Mock<IMQTTReceiver>();

        var legReceived = default(TrainLeg);

        var databaseConnectorMock = GetDatabaseConnectorMock(
            addRealtimeCallback: l => legReceived = l);

        var settingsPath = Path.GetFullPath(SettingsPath);

        var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, databaseConnectorMock, stateHandlerMock, multicastReceiver.Object, mqttReceiver.Object))
            .Build();

        using var cancellationTokenSource = new CancellationTokenSource();

        try
        {
            await host.StartAsync(cancellationTokenSource.Token);

            stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));

            const string messageContent = "{\"zugnummer\":\"13\",\"decoder\":null,\"simulationszeit\":\"1970-01-01 01:00:00\",\"betriebsstelle\":\"BGS\",\"signaltyp\":\"ESig\",\"start_gleis\":\"1\",\"ziel_gleis\":\"2\",\"modus\":\"istzeit\"}";
            multicastReceiver.Raise(m => m.MessageReceivedEvent += null, new MessageReceivedArgs(messageContent));

            await Task.Delay(1000, CancellationToken.None);

            Assert.NotNull(legReceived);

            Assert.Equal("1", legReceived.EBuEfGleisVon);
            Assert.Equal("2", legReceived.EBuEfGleisNach);
            Assert.Equal("2", legReceived.IVUGleis);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
            host.Dispose();
        }
    }

    [Fact]
    public async Task MessageReceived_DifferentDate_CompletesWithoutException()
    {
        //For testing the import on a local application server, the settings must be adjusted:
        //
        //<Division>[Set correct division]</Division>
        //<Host>[Set hostname of app server]</Host>
        var stateHandlerMock = GetStateHandlerMock();
        var multicastReceiver = new Mock<IMulticastReceiver>();
        var mqttReceiver = new Mock<IMQTTReceiver>();

        var testDate = new DateTime(2022, 8, 4);
        var databaseConnectorMock = GetDatabaseConnectorMock(
            ivuDatum: testDate);

        var settingsPath = Path.GetFullPath(SettingsPath);

        var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, databaseConnectorMock, stateHandlerMock, multicastReceiver.Object, mqttReceiver.Object))
            .Build();

        using var cancellationTokenSource = new CancellationTokenSource();

        try
        {
            await host.StartAsync(cancellationTokenSource.Token);

            stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));

            const string messageContent = "{\"zugnummer\":\"13\",\"decoder\":null,\"simulationszeit\":\"1970-01-01 01:00:00\",\"betriebsstelle\":\"BGS\",\"signaltyp\":\"ESig\",\"start_gleis\":\"1\",\"ziel_gleis\":\"2\",\"modus\":\"istzeit\"}";
            multicastReceiver.Raise(m => m.MessageReceivedEvent += null, new MessageReceivedArgs(messageContent));

            await Task.Delay(1000, CancellationToken.None);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
            host.Dispose();
        }
    }

    [Theory]
    [InlineData("OTHER", StateType.InPreparation)]
    [InlineData("OTHER", StateType.IsRunning)]
    [InlineData("SESSION", StateType.InPreparation)]
    public async Task SessionChanged_RestartWithoutEnd_SendsAllocationsAgain(string secondSessionKey,
        StateType secondState)
    {
        var stateHandlerMock = GetStateHandlerMock();
        var databaseConnectorMock = GetDatabaseConnectorMock();
        var realtimeSenderMock = new Mock<IRealtimeSender>();

        var session = new EBuEfSession
        {
            IVUDatum = DateTime.Today,
            SessionKey = "SESSION",
        };
        databaseConnectorMock
            .Setup(m => m.GetEBuEfSessionAsync())
            .ReturnsAsync(() => session);
        databaseConnectorMock
            .Setup(m => m.GetVehicleAllocationsAsync())
            .ReturnsAsync([new VehicleAllocation()]);

        var settingsPath = Path.GetFullPath(SettingsPath);

        using var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services =>
            {
                ConfigureServices(services, databaseConnectorMock, stateHandlerMock, Mock.Of<IMulticastReceiver>(), Mock.Of<IMQTTReceiver>());
                services.AddSingleton(realtimeSenderMock.Object);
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

        realtimeSenderMock.Verify(
            s => s.Add(It.IsAny<IEnumerable<VehicleAllocation>>()),
            Times.Exactly(2));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SessionChanged_RunningAfterPause_InitializesAgain()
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

        using var cancellationTokenSource = new CancellationTokenSource();

        try
        {
            await host.StartAsync(cancellationTokenSource.Token);
            Assert.False(wasCalled);

            stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
            Assert.True(wasCalled);

            wasCalled = false;

            stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsPaused));
            Assert.False(wasCalled);

            stateHandlerMock.Raise(s => s.SessionChangedEvent += default, new StateChangedArgs(StateType.IsRunning));
            Assert.True(wasCalled);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
            host.Dispose();
        }
    }

    #endregion Public Methods

    #region Private Methods

    private static void ConfigureServices(IServiceCollection services, Mock<IDatabaseConnector> databaseConnectorMock,
        Mock<IStateHandler> stateHandlerMock, IMulticastReceiver multicastReceiver, IMQTTReceiver mQTTReceiver)
    {
        services.AddHostedService<Workers.Vehicle.Worker>();

        services.AddTransient<Mock<ILogger>>();
        services.AddSingleton(databaseConnectorMock.Object);
        services.AddSingleton(stateHandlerMock.Object);

        services.AddSingleton(multicastReceiver);
        services.AddSingleton(mQTTReceiver);
        services.AddSingleton<IMessage2LegConverter, Services.Message2LegConverter.Converter>();

        services.AddSingleton<IRealtimeSender, Services.RealtimeSender.AppServerSender>();
    }

    #endregion Private Methods
}
