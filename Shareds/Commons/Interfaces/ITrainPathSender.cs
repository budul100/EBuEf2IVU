using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.Models;

namespace EBuEf2IVU.Shareds.Commons.Interfaces;

public interface ITrainPathSender
{
    #region Public Methods

    void Add(IEnumerable<TrainRun> trainRuns);

    Task ExecuteAsync(CancellationToken cancellationToken);

    void Initialize(string? host, int port, bool isHttps, string? username, string? password, string? path,
        int? retryTime, int? timeoutInSecs, string? infrastructureManager, string? orderingTransportationCompany,
        string? stoppingReasonStop, string? stoppingReasonPass, string? trainPathStateRun, string? trainPathStateAltered,
        string? trainPathStateCancelled, string? importProfile, IEnumerable<string>? ignoreTrainTypes,
        bool logRequests);

    // Has to be set before the session whose train runs are filtered by these locations.
    void SetLocationShortnames(IEnumerable<string>? locationShortnames);

    void SetSession(DateTime ivuDatum, string? sessionKey);

    #endregion Public Methods
}
