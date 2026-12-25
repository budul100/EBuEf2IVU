using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Services.DatabaseConnector;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;
using EBuEf2IVU.Shareds.TestsBase;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using MySqlConnector;

namespace EBuEf2IVU.DatabaseConnectorTests;

public class ConnectorTests
    : Base, IDisposable
{
    #region Private Fields

    private const string NoPasswordMessage = "No database password, set the user secrets of the Host project or MYSQL_STD_PASSWORD.";
    private const string SettingsPath = "../../../Tests.xml";

    private readonly CancellationTokenSource cancellationTokenSource;
    private readonly IConfigurationRoot config;

    #endregion Private Fields

    #region Public Constructors

    public ConnectorTests()
    {
        var path = Path.GetFullPath(SettingsPath);

        var configBuilder = new ConfigurationBuilder();
        configBuilder.AddXmlFile(
            path: path,
            optional: false,
            reloadOnChange: false);
        configBuilder.AddUserSecrets(
            assembly: typeof(ConnectorTests).Assembly,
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
    public async Task SetCrewingsAsync_CrewingElement_LogsNoException()
    {
        var hasException = false;

        var loggerMock = GetLoggerMock<Connector>(() => hasException = true);

        var settingsPath = Path.GetFullPath(SettingsPath);

        var host = Host
            .CreateDefaultBuilder()
            .GetHostBuilder()
            .ConfigureAppConfiguration((_, config) => config.ConfigureAppConfiguration(settingsPath))
            .ConfigureServices(services => ConfigureServices(services, loggerMock))
            .Build();

        var connector = host.Services.GetService<IDatabaseConnector>();

        var connectorSettings = config
            .GetSection(EBuEfDBConnectorSettings.SectionName)
            .Get<EBuEfDBConnectorSettings>();

        var connectionString = connectorSettings.GetDBConnectionString();

        Assert.SkipWhen(
            condition: string.IsNullOrEmpty(new MySqlConnectionStringBuilder(connectionString ?? string.Empty).Password),
            reason: NoPasswordMessage);

        Assert.NotNull(connector);

        connector.Initialize(
            connectionString: connectionString,
            // Without retries an unreachable database fails the test with its error instead of hanging.
            retryTime: null,
            cancellationToken: new CancellationToken());

        var crewingElement = new CrewingElement
        {
            BetriebsstelleVon = "XBG",
            BetriebsstelleNach = "XWF",
            DienstKurzname = "Test",
            PersonalNachname = "Test",
            PersonalNummer = "XYZ1000",
            Zugnummer = "103",
            ZugnummerVorgaenger = "101"
        };

        await connector.SetCrewingsAsync([crewingElement]);

        Assert.False(hasException);
    }

    #endregion Public Methods

    #region Private Methods

    private static void ConfigureServices(IServiceCollection services, Mock<ILogger<Connector>> loggerMock)
    {
        services.AddSingleton(loggerMock.Object);
        services.AddSingleton<IDatabaseConnector, Connector>();
    }

    #endregion Private Methods
}
