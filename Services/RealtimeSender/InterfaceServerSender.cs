using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Threading.Tasks;
using EBuEf2IVU.Services.RealtimeSender.Converters;
using EBuEf2IVU.Services.RealtimeSender.Models;
using EBuEf2IVU.Shareds.Commons.Extensions;
using EBuEf2IVU.Shareds.Commons.Settings;
using Microsoft.Extensions.Logging;
using RealtimeSenderIS;

namespace EBuEf2IVU.Services.RealtimeSender;

// Sends to the IVU interface server.
public sealed class InterfaceServerSender(ILogger<InterfaceServerSender> logger)
    : SenderBase(logger)
{
    #region Private Fields

    private RealTimeInformationImportFacade? client;

    #endregion Private Fields

    #region Internal Methods

    // Allows tests to replace the WCF client by a mock.
    internal void SetClient(RealTimeInformationImportFacade facade)
    {
        client = facade;
    }

    #endregion Internal Methods

    #region Private Protected Methods

    private protected override void InitializeTransport(RealtimeSenderSettings settings)
    {
        var endpoint = settings.GetIVUIFServerEndpoint();

        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        var facadeClient = new RealTimeInformationImportFacadeClient();
        facadeClient.Endpoint.Address = new EndpointAddress(endpoint);

        client = facadeClient;
    }

    private protected override async Task<IEnumerable<ImportError>?> SendAsync(RealtimeInfo info)
    {
        var facade = client
            ?? throw new InvalidOperationException("The sender has not been initialized.");

        var response = await facade.importRealTimeInfoAsync(new importRealTimeInfoRequest([info.ToInterfaceServerTO()]));

        var result = response.importRealTimeInfoResponse1?
            .Select(e => new ImportError(
                Code: e.code,
                Message: e.message)).ToArray();

        return result;
    }

    #endregion Private Protected Methods
}
