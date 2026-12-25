using System;
using System.Globalization;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Settings;
using MySqlConnector;

namespace EBuEf2IVU.CommonsTests;

[Collection(EnvironmentCollection.Name)]
public class SettingsTests
{
    #region Public Methods

    [Fact]
    public void GetDBConnectionString_AllVariablesSet_IgnoresSettings()
    {
        using var environment = new EnvironmentScope(
            (EBuEfDBConnectorSettings.EnvironmentDBHost, "envhost"),
            (EBuEfDBConnectorSettings.EnvironmentDBName, "envdb"),
            (EBuEfDBConnectorSettings.EnvironmentDBUser, "envuser"),
            (EBuEfDBConnectorSettings.EnvironmentDBPassword, "a;b=\"c'd"));

        var result = new MySqlConnectionStringBuilder(GetConnectorSettings().GetDBConnectionString()!);

        Assert.Equal("envhost", result.Server);
        Assert.Equal("envdb", result.Database);
        Assert.Equal("envuser", result.UserID);
        Assert.Equal("a;b=\"c'd", result.Password);
        Assert.Equal(MySqlSslMode.Disabled, result.SslMode);
    }

    [Fact]
    public void GetDBConnectionString_NoVariablesSet_ReturnsSettings()
    {
        using var environment = new EnvironmentScope(
            (EBuEfDBConnectorSettings.EnvironmentDBHost, null),
            (EBuEfDBConnectorSettings.EnvironmentDBName, null),
            (EBuEfDBConnectorSettings.EnvironmentDBUser, null),
            (EBuEfDBConnectorSettings.EnvironmentDBPassword, null));

        var settings = GetConnectorSettings();

        Assert.Equal(settings.ConnectionString, settings.GetDBConnectionString());
    }

    [Fact]
    public void GetDBConnectionString_PasswordVariableSet_CompletesSettings()
    {
        using var environment = new EnvironmentScope(
            (EBuEfDBConnectorSettings.EnvironmentDBHost, null),
            (EBuEfDBConnectorSettings.EnvironmentDBName, null),
            (EBuEfDBConnectorSettings.EnvironmentDBUser, null),
            (EBuEfDBConnectorSettings.EnvironmentDBPassword, "a;b"));

        var result = new MySqlConnectionStringBuilder(GetConnectorSettings().GetDBConnectionString()!);

        Assert.Equal("xmlhost", result.Server);
        Assert.Equal(3307u, result.Port);
        Assert.Equal("xmluser", result.UserID);
        Assert.Equal("a;b", result.Password);
    }

    [Fact]
    public void GetIVUAppServerCredentials_VariablesSet_ReturnEnvironmentValues()
    {
        var settings = new RealtimeSenderSettings
        {
            Username = "xmluser",
            Password = "xmlpassword",
        };

        using (new EnvironmentScope(
            (ConnectorIVUBase.EnvironmentUser, null),
            (ConnectorIVUBase.EnvironmentPassword, null)))
        {
            Assert.Equal("xmluser", settings.GetIVUAppServerUser());
            Assert.Equal("xmlpassword", settings.GetIVUAppServerPassword());
        }

        using (new EnvironmentScope(
            (ConnectorIVUBase.EnvironmentUser, "envuser"),
            (ConnectorIVUBase.EnvironmentPassword, "envpassword")))
        {
            Assert.Equal("envuser", settings.GetIVUAppServerUser());
            Assert.Equal("envpassword", settings.GetIVUAppServerPassword());
        }
    }

    [Fact]
    public void Getters_EnvironmentVariablesSet_ReturnEnvironmentValues()
    {
        const string endpoint = "testpoint";
        Environment.SetEnvironmentVariable(RealtimeSenderSettings.EnvironmentIVUIFEndpoint, endpoint);

        Assert.Equal(endpoint, default(RealtimeSenderSettings).GetIVUIFServerEndpoint());

        const string host = "testhost";
        Environment.SetEnvironmentVariable(ConnectorIVUBase.EnvironmentHost, host);

        Assert.Equal(host, default(RealtimeSenderSettings).GetIVUAppServerHost());

        const int port = 9999;
        Environment.SetEnvironmentVariable(ConnectorIVUBase.EnvironmentPort, port.ToString(CultureInfo.InvariantCulture));

        Assert.Equal(port, default(RealtimeSenderSettings).GetIVUAppServerPort());

        const bool isHttps = true;
        Environment.SetEnvironmentVariable(ConnectorIVUBase.EnvironmentIsHttps, isHttps.ToString());

        Assert.Equal(isHttps, default(RealtimeSenderSettings).IsIVUAppServerHttps());
    }

    #endregion Public Methods

    #region Private Methods

    private static EBuEfDBConnectorSettings GetConnectorSettings()
    {
        var result = new EBuEfDBConnectorSettings
        {
            ConnectionString = "SERVER=xmlhost;PORT=3307;DATABASE=xmldb;User ID=xmluser;SslMode=none;",
        };

        return result;
    }

    #endregion Private Methods
}
