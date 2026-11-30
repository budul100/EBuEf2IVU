using System;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Settings;

namespace EBuEf2IVU.CommonsTests
{
    public class SettingsTests
    {
        #region Public Methods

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
            Environment.SetEnvironmentVariable(ConnectorIVUBase.EnvironmentPort, port.ToString());

            Assert.Equal(port, default(RealtimeSenderSettings).GetIVUAppServerPort());

            const bool isHttps = true;
            Environment.SetEnvironmentVariable(ConnectorIVUBase.EnvironmentIsHttps, isHttps.ToString());

            Assert.Equal(isHttps, default(RealtimeSenderSettings).IsIVUAppServerHttps());
        }

        #endregion Public Methods
    }
}
