using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CredentialChannelFactory;
using CredentialChannelFactory.Configuration;
using CredentialChannelFactory.Endpoint;
using EBuEf2IVU.Services.RealtimeSender.Converters;
using EBuEf2IVU.Services.RealtimeSender.Models;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Settings;
using Microsoft.Extensions.Logging;
using RealtimeSender;

namespace EBuEf2IVU.Services.RealtimeSender;

// Sends to the IVU application server (authenticated).
public sealed class AppServerSender(ILogger<AppServerSender> logger)
    : SenderBase(logger)
{
    #region Private Fields

    private Func<RealTimeInformationImportFacadeChannel>? channelProvider;

    #endregion Private Fields

    #region Internal Methods

    // Allows tests to replace the WCF channel by a mock, the production code uses the channel factory.
    internal void SetChannelProvider(Func<RealTimeInformationImportFacadeChannel> provider)
    {
        channelProvider = provider;
    }

    #endregion Internal Methods

    #region Private Protected Methods

    private protected override void InitializeTransport(RealtimeSenderSettings settings)
    {
        var host = settings.GetIVUAppServerHost();
        var userName = settings.GetIVUAppServerUser();
        var password = settings.GetIVUAppServerPassword();

        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrEmpty(settings.Path);
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var endpoint = new WcfEndpoint(
            host: host,
            port: settings.GetIVUAppServerPort(),
            path: settings.Path,
            isHttps: settings.IsIVUAppServerHttps());

        var configuration = new WcfConfiguration
        {
            IgnoreCertificateErrors = true
        };

        var channelFactory = new Factory<RealTimeInformationImportFacadeChannel>(
            endpoint: endpoint,
            userName: userName,
            password: password,
            configuration: configuration);

        channelProvider = channelFactory.Get;
    }

    private protected override async Task<IEnumerable<ImportError>?> SendAsync(RealtimeInfo info)
    {
        var provider = channelProvider
            ?? throw new InvalidOperationException("The sender has not been initialized.");

        using var channel = provider();

        var response = await channel.importRealTimeInfoAsync(new importRealTimeInfo([info.ToAppServerTO()]));

        var result = response.importRealTimeInfoResponse1?
            .Select(e => new ImportError(
                Code: e.code,
                Message: e.message)).ToArray();

        return result;
    }

    #endregion Private Protected Methods
}
