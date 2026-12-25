using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EBuEf2IVU.Shareds.Commons.Models;
using EBuEf2IVU.Shareds.Commons.Settings;

namespace EBuEf2IVU.Shareds.Commons.Interfaces;

public interface IRealtimeSender
{
    #region Public Methods

    void Add(IEnumerable<VehicleAllocation> trainAllocations);

    void Add(TrainLeg? trainLeg);

    Task ExecuteAsync(CancellationToken cancellationToken);

    void Initialize(RealtimeSenderSettings settings);

    void SetSession(DateTime ivuDatum, TimeSpan sessionStart);

    #endregion Public Methods
}
