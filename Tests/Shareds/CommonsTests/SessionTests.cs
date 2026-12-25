using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.EventsArgs;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MySqlConnector;

namespace EBuEf2IVU.CommonsTests;

// Database must be activated for tests!
// Check hosts file on C:\Windows\System32\drivers\etc for the following entry:
// 127.0.0.1 db.ebuef
// Check that the DB user ebuef2ivucore with rights for SELECT, INSERT, UPDATE is created
[Collection(EnvironmentCollection.Name)]
public class SessionTests
    : IDisposable
{
    #region Private Fields

    private const string NoPasswordMessage = "No database password, set the user secrets of the Host project or MYSQL_STD_PASSWORD.";
    private const string NoSessionMessage = "No session in the state InPreparation, IsRunning or IsPaused found in the test database.";

    private readonly CancellationTokenSource cancellationTokenSource;
    private readonly IConfigurationRoot config;

    #endregion Private Fields

    #region Public Constructors

    public SessionTests()
    {
        var path = Path.GetFullPath("../../../../../../Shareds/Host/Settings/settings.path.local.xml");

        var configBuilder = new ConfigurationBuilder();
        configBuilder.AddXmlFile(
            path: path,
            optional: false,
            reloadOnChange: false);
        configBuilder.AddUserSecrets(
            assembly: typeof(SessionTests).Assembly,
            optional: true,
            reloadOnChange: false);

        config = configBuilder.Build();
        cancellationTokenSource = new CancellationTokenSource();
    }

    #endregion Public Constructors

    #region Public Methods

    public void Dispose()
    {
        cancellationTokenSource?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task ExecuteAsync_NoActiveSession_DoesNotRaiseRunningEvent()
    {
        var connectorSettings = config
            .GetSection(EBuEfDBConnectorSettings.SectionName)
            .Get<EBuEfDBConnectorSettings>();

        var multicastReceiverMock = new Mock<IMulticastReceiver>();
        var mqttReceiverMock = new Mock<IMQTTReceiver>();
        var loggerMock = new Mock<ILogger<Services.StateHandler.Handler>>();

        var databaseConnectorMock = new Mock<IDatabaseConnector>();
        databaseConnectorMock.Setup(c => c.GetEBuEfSessionActiveAsync()).Returns(Task.FromResult(false));

        var sessionStateHandler = new Services.StateHandler.Handler(
            logger: loggerMock.Object,
            databaseConnector: databaseConnectorMock.Object,
            multicastReceiver: multicastReceiverMock.Object,
            mqttReceiver: mqttReceiverMock.Object);

        var wasCalled = false;
        sessionStateHandler.SessionChangedEvent += (o, e) => wasCalled = e.StateType == StateType.IsRunning;

        await sessionStateHandler.ExecuteAsync(cancellationTokenSource.Token);

        Assert.False(wasCalled);
    }

    [Fact]
    public void ExecuteAsync_RunningSession_RaisesRunningEvent()
    {
        var connectorSettings = config
            .GetSection(EBuEfDBConnectorSettings.SectionName)
            .Get<EBuEfDBConnectorSettings>();

        var multicastReceiverMock = new Mock<IMulticastReceiver>();
        var mqttReceiverMock = new Mock<IMQTTReceiver>();
        var loggerMock = new Mock<ILogger<Services.StateHandler.Handler>>();

        var databaseConnectorMock = new Mock<IDatabaseConnector>();
        databaseConnectorMock
            .Setup(c => c.GetEBuEfSessionAsync())
            .ReturnsAsync(new EBuEfSession { Status = StateType.IsRunning });

        var sessionStateHandler = new Services.StateHandler.Handler(
            logger: loggerMock.Object,
            databaseConnector: databaseConnectorMock.Object,
            multicastReceiver: multicastReceiverMock.Object,
            mqttReceiver: mqttReceiverMock.Object);

        var wasCalled = false;
        sessionStateHandler.SessionChangedEvent += (o, e) => wasCalled = e.StateType == StateType.IsRunning;

        Task.WhenAny(sessionStateHandler.ExecuteAsync(cancellationTokenSource.Token));

        Assert.True(wasCalled);
    }

    [Fact]
    public async Task GetEBuEfSessionAsync_SessionInDatabase_ReturnsSessionData()
    {
        var loggerMock = new Mock<ILogger<Services.DatabaseConnector.Connector>>();

        var databaseConnector = new Services.DatabaseConnector.Connector(loggerMock.Object);

        var connectorSettings = config
            .GetSection(EBuEfDBConnectorSettings.SectionName)
            .Get<EBuEfDBConnectorSettings>();

        var connectionString = connectorSettings.GetDBConnectionString();

        Assert.SkipWhen(
            condition: string.IsNullOrEmpty(new MySqlConnectionStringBuilder(connectionString ?? string.Empty).Password),
            reason: NoPasswordMessage);

        databaseConnector.Initialize(
            connectionString: connectionString,
            // Without retries an unreachable database fails the test with its error instead of hanging.
            retryTime: null,
            cancellationToken: new CancellationToken());

        var query = await databaseConnector.GetEBuEfSessionAsync();

        Assert.SkipWhen(query is null, NoSessionMessage);
        Assert.NotNull(query);

        var curOffset = TimeZoneInfo.Local.BaseUtcOffset;
        var expOffset = TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time").BaseUtcOffset;

        // The values must possibly adjusted if a new database was imported
        Assert.Equal(query.IVUDatum.Date, query.IVUDatum);
        Assert.Equal(DayOfWeek.Friday, query.Wochentag);
        Assert.Equal(new TimeSpan(10, 0, 0).Add(curOffset).Subtract(expOffset), query.SessionStart);
    }

    [Fact]
    public void MessageReceived_PreparationTwice_RaisesEventTwice()
    {
        var connectorSettings = config
            .GetSection(EBuEfDBConnectorSettings.SectionName)
            .Get<EBuEfDBConnectorSettings>();

        var multicastReceiverMock = new Mock<IMulticastReceiver>();
        var mqttReceiverMock = new Mock<IMQTTReceiver>();
        var loggerMock = new Mock<ILogger<Services.StateHandler.Handler>>();

        var databaseConnectorMock = new Mock<IDatabaseConnector>();

        var sessionStateHandler = new Services.StateHandler.Handler(
            logger: loggerMock.Object,
            databaseConnector: databaseConnectorMock.Object,
            multicastReceiver: multicastReceiverMock.Object,
            mqttReceiver: mqttReceiverMock.Object);

        sessionStateHandler.Initialize(
            host: default,
            port: default,
            retryTime: 30,
            startPattern: "ZN SET DISPATCH",
            statusPattern: "SESSION NEW STATUS $");

        var eventsSend = 0;
        sessionStateHandler.SessionChangedEvent += (o, e) =>
        {
            if (e.StateType == StateType.InPreparation)
            {
                eventsSend++;
            }
        };

        Task.WhenAny(sessionStateHandler.ExecuteAsync(cancellationTokenSource.Token));

        multicastReceiverMock.Raise(r => r.MessageReceivedEvent += null, new MessageReceivedArgs("SESSION NEW STATUS 1"));
        multicastReceiverMock.Raise(r => r.MessageReceivedEvent += null, new MessageReceivedArgs("SESSION NEW STATUS 1"));

        Assert.Equal(2, eventsSend);
    }

    #endregion Public Methods
}
