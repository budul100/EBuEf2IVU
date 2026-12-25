using System.Collections.Generic;

namespace EBuEf2IVU.Services.RealtimeSender.Models;

// Transport neutral content of one realtime message.
internal sealed record RealtimeInfo
{
    #region Public Properties

    public required int Classifier { get; init; }

    public required string? DeviceId { get; init; }

    public required string Division { get; init; }

    public required int EventCode { get; init; }

    public required string StopArea { get; init; }

    public required long TimeStamp { get; init; }

    public required string? Track { get; init; }

    public required string? TripNumber { get; init; }

    public required IReadOnlyList<string> Vehicles { get; init; }

    #endregion Public Properties
}
