using System;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.Models;

namespace EBuEf2IVU.Services.RealtimeSender.Extensions;

internal static class SenderExtensions
{
    #region Public Methods

    public static int GetClassifier(this TrainLeg leg)
    {
        var result = leg.IstPrognose
            ? RealtimeInfoConstants.ClassifierPrognosis
            : RealtimeInfoConstants.ClassifierActual;

        return result;
    }

    public static int GetEventcode(this TrainLeg leg)
    {
        return leg.IVULegTyp switch
        {
            LegType.Durchfahrt => RealtimeInfoConstants.EventCodePassing,
            LegType.Ankunft => RealtimeInfoConstants.EventCodeArrival,
            _ => RealtimeInfoConstants.EventCodeDeparture,
        };
    }

    public static long ToUnixTimestamp(this DateTime originalDate)
    {
        // The offset is determined per value, so a change of the daylight saving time during the runtime is respected.
        var offset = originalDate.Kind == DateTimeKind.Utc
            ? TimeSpan.Zero
            : TimeZoneInfo.Local.GetUtcOffset(originalDate);

        var result = new DateTimeOffset(
            dateTime: DateTime.SpecifyKind(originalDate, DateTimeKind.Unspecified),
            offset: offset);

        return result.ToUnixTimeMilliseconds();
    }

    #endregion Public Methods
}
