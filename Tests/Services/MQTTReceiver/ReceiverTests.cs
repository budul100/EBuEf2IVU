using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Services.MQTTReceiver;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.TestsBase;
using MQTTnet;
using MQTTnet.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace EBuEf2IVU.MQTTReceiverTests;

public class ReceiverTests
    : Base
{
    #region Private Fields

    private const string MqttServer = "localhost";
    private const string MqttTopic = "samples/tests";
    // Own port, so that the reconnect test does not collide with a running broker.
    private const int ReconnectPort = 18830;
    private const string SettingsPath = "../../../Tests.xml";

    #endregion Private Fields

    #region Public Methods

    [Fact]
    public async Task ExecuteAsync_BrokerRestarted_ReconnectsAndReceives()
    {
        const string host = "127.0.0.1";

        var serverOptions = new MqttServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointPort(ReconnectPort)
            .WithDefaultEndpointBoundIPV6Address(IPAddress.None)
            .Build();

        using var server = new MqttServerFactory().CreateMqttServer(serverOptions);

        await server.StartAsync();

        using var receiver = new Receiver(GetLoggerMock<Receiver>().Object);

        var messageReceivedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.MessageReceivedEvent += (_, _) => messageReceivedTcs.TrySetResult();

        receiver.Initialize(
            host: host,
            port: ReconnectPort,
            topic: MqttTopic,
            retryTime: 1,
            messageType: string.Empty);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var receiverTask = receiver.ExecuteAsync(cts.Token);

        await Task.Delay(1000, TestContext.Current.CancellationToken);

        await server.StopAsync();
        await server.StartAsync();

        using var client = new MqttClientFactory().CreateMqttClient();

        await client.ConnectAsync(
            options: new MqttClientOptionsBuilder().WithTcpServer(host, ReconnectPort).Build(),
            cancellationToken: TestContext.Current.CancellationToken);

        var applicationMessage = new MqttApplicationMessageBuilder()
            .WithTopic(MqttTopic)
            .WithPayload("testmessage")
            .Build();

        // The receiver reconnects after the retry time, messages published before that are lost.
        for (var attempt = 0; attempt < 20 && !messageReceivedTcs.Task.IsCompleted; attempt++)
        {
            await client.PublishAsync(applicationMessage, TestContext.Current.CancellationToken);
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        Assert.True(messageReceivedTcs.Task.IsCompletedSuccessfully);
        Assert.False(receiverTask.IsCompleted);

        await cts.CancelAsync();
        await server.StopAsync();
    }

    [Fact]
    public async Task ExecuteAsync_MessagePublished_RaisesMessageReceivedEvent()
    {
        var serverFactory = new MqttServerFactory();

        var serverOptions = new MqttServerOptionsBuilder()
            .WithDefaultEndpoint()
            .Build();

        using var server = serverFactory.CreateMqttServer(serverOptions);

        await server.StartAsync();

        var clientFactory = new MqttClientFactory();

        using var client = clientFactory.CreateMqttClient();

        var senderOptions = new MqttClientOptionsBuilder()
            .WithTcpServer(MqttServer).Build();

        await client.ConnectAsync(senderOptions, TestContext.Current.CancellationToken);

        var hasException = false;

        var loggerMock = GetLoggerMock<Receiver>(() => hasException = true);

        var settingsPath = Path.GetFullPath(SettingsPath);

        var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, loggerMock))
            .Build();

        const string payload = "testmessage";
        var messageReceivedTcs = new TaskCompletionSource<bool>();

        var receiver = host.Services.GetService<IMQTTReceiver>();
        Assert.NotNull(receiver);

        receiver.MessageReceivedEvent += (s, e) =>
        {
            if (e.Content == payload)
            {
                messageReceivedTcs.TrySetResult(true);
            }
        };

        receiver.Initialize(
            server: MqttServer,
            port: default,
            topic: MqttTopic,
            retryTime: 30,
            messageType: string.Empty);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var receiverTask = receiver.ExecuteAsync(cts.Token);

        await Task.Delay(2000, TestContext.Current.CancellationToken);

        var applicationMessage = new MqttApplicationMessageBuilder()
            .WithTopic(MqttTopic)
            .WithPayload(payload)
            .Build();

        await client.PublishAsync(applicationMessage, TestContext.Current.CancellationToken);

        var completedTask = await Task.WhenAny(
            messageReceivedTcs.Task,
            Task.Delay(5000, TestContext.Current.CancellationToken));

        var hasReceived = completedTask == messageReceivedTcs.Task
            && await messageReceivedTcs.Task;

        await client.DisconnectAsync(cancellationToken: TestContext.Current.CancellationToken);

        cts.Cancel();

        try
        {
            await Task.WhenAny(
                receiverTask,
                Task.Delay(2000, TestContext.Current.CancellationToken));
        }
        catch
        { }

        await server.StopAsync();

        Assert.False(hasException);
        Assert.True(hasReceived);
    }

    #endregion Public Methods

    #region Private Methods

    private static void ConfigureServices(IServiceCollection services, Mock<ILogger<Receiver>> loggerMock)
    {
        services.AddSingleton(loggerMock.Object);
        services.AddSingleton<IMQTTReceiver, Receiver>();
    }

    #endregion Private Methods
}
