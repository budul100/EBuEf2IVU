using System;
using System.Collections.Generic;
using System.Linq;
using EBuEf2IVU.Services.RealtimeSender.Extensions;
using EBuEf2IVU.Services.RealtimeSender.Models;
using EBuEf2IVU.Shareds.Commons.Models;
using Microsoft.Extensions.Logging;

namespace EBuEf2IVU.Services.RealtimeSender.Converters;

internal sealed class Message2RealtimeInfo(ILogger logger, string division)
{
    #region Private Fields

    private const string EnvironmentComputer = "COMPUTERNAME";

    private readonly string? deviceID = Environment.GetEnvironmentVariable(EnvironmentComputer);

    private DateTime? ivuDatum;
    private TimeSpan sessionStart;

    #endregion Private Fields

    #region Public Methods

    public RealtimeInfo? Convert(VehicleAllocation allocation)
    {
        var result = default(RealtimeInfo?);

        if (ivuDatum.HasValue)
        {
            var ivuTimestamp = ivuDatum.Value.Add(sessionStart);

            result = GetRealtimeInfo(
                eventCode: RealtimeInfoConstants.EventCodeAllocation,
                classifier: RealtimeInfoConstants.ClassifierActual,
                tripNumber: allocation.Zugnummer,
                timeStamp: ivuTimestamp,
                stopArea: allocation.Betriebsstelle,
                track: allocation.Gleis,
                vehicles: allocation.Fahrzeuge);
        }
        else
        {
            logger.LogWarning(
                message: "Der Konverter für Realtime-Messages wurde noch nicht initialisiert.");
        }

        return result;
    }

    public RealtimeInfo? Convert(TrainLeg leg)
    {
        var result = default(RealtimeInfo?);

        if (ivuDatum.HasValue)
        {
            var ivuTimestamp = ivuDatum.Value.Add(leg.IVUZeit);

            result = GetRealtimeInfo(
                eventCode: leg.GetEventcode(),
                classifier: leg.GetClassifier(),
                tripNumber: leg.Zugnummer,
                timeStamp: ivuTimestamp,
                stopArea: leg.IVUNetzpunkt,
                track: leg.IVUGleis,
                vehicles: leg.Fahrzeuge);
        }
        else
        {
            logger.LogWarning(
                message: "Der Konverter für Realtime-Messages wurde noch nicht initialisiert.");
        }

        return result;
    }

    public void Initialize(DateTime ivuDatum, TimeSpan sessionStart)
    {
        this.ivuDatum = ivuDatum;
        this.sessionStart = sessionStart;
    }

    #endregion Public Methods

    #region Private Methods

    private RealtimeInfo? GetRealtimeInfo(int eventCode, int classifier, string? tripNumber, DateTime timeStamp,
        string? stopArea, string? track, IEnumerable<string> vehicles)
    {
        var result = default(RealtimeInfo?);

        if (!string.IsNullOrWhiteSpace(stopArea))
        {
            try
            {
                var unixTimeStamp = timeStamp.ToUnixTimestamp();

                result = new RealtimeInfo
                {
                    Classifier = classifier,
                    DeviceId = deviceID,
                    Division = division,
                    EventCode = eventCode,
                    StopArea = stopArea,
                    TimeStamp = unixTimeStamp,
                    Track = track,
                    TripNumber = tripNumber,
                    Vehicles = vehicles?.Where(v => !string.IsNullOrEmpty(v)).ToArray() ?? [],
                };

                return result;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Fehler beim Erzeugen einer Ist-Zeit-Nachrichten für IVU.rail: {message}",
                    exception.Message);
            }
        }

        return result;
    }

    #endregion Private Methods
}
