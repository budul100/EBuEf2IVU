using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EBuEf2IVU.Services.TrainPathSender.Extensions;
using EBuEf2IVU.Shareds.Commons.Models;
using EnumerableExtensions;
using TrainPathImportService110;

namespace EBuEf2IVU.Services.TrainPathSender.Converters;

internal sealed class TrainRun2ImportPaths(string? infrastructureManager, string? orderingTransportationCompany,
    string? stoppingReasonStop, string? stoppingReasonPass, State trainPathStateRun, State trainPathStateAltered,
    State trainPathStateCancelled, string? importProfile)
{
    #region Private Fields

    private HashSet<string> locationShortnameSet = [];
    private string? sessionKey;
    private TimetableVersion? timetableVersion;

    #endregion Private Fields

    #region Public Methods

    public importTrainPathsRequest? Convert(IEnumerable<TrainRun> trainRuns)
    {
        var result = default(importTrainPathsRequest?);

        if (trainRuns.AnyItem())
        {
            // The set can be replaced meanwhile, one request has to use the same set throughout.
            var locations = locationShortnameSet;

            var stopPoints = GetNetworkPointKeys(
                trainRuns: trainRuns,
                locations: locations).ToArray();

            var trainPaths = GetTrainPaths(
                trainRuns: trainRuns,
                locations: locations).ToArray();

            var request = new TrainPathImportRequest
            {
                importProfile = importProfile,
                stopPoints = stopPoints,
                timetableVersions = timetableVersion.AsArray(),
                trainPaths = trainPaths,
            };

            result = new importTrainPathsRequest
            {
                trainPathImportRequest = request,
            };
        }

        return result;
    }

    public void Initialize(DateTime ivuDatum, string? sessionKey)
    {
        this.sessionKey = sessionKey;

        timetableVersion = ivuDatum.GetTimetableVersion();
    }

    public void SetLocationShortnames(IEnumerable<string>? locationShortnames)
    {
        locationShortnameSet = locationShortnames?.ToHashSet() ?? [];
    }

    #endregion Public Methods

    #region Private Methods

    private static IEnumerable<NetworkPointKey> GetNetworkPointKeys(IEnumerable<TrainRun> trainRuns,
        HashSet<string> locations)
    {
        var networkPoints = trainRuns
            .SelectMany(r => r.Positions)
            .Select(p => p.Betriebsstelle)
            .OfType<string>().Distinct()
            .Where(b => locations.Count == 0 || locations.Contains(b)).ToArray();

        foreach (var networkPoint in networkPoints)
        {
            var result = new NetworkPointKey
            {
                abbreviation = networkPoint,
                id = networkPoint,
                stopType = StopType.STOP_POST,
            };

            yield return result;
        }
    }

    private IEnumerable<string?> GetStoppingReasons(TrainPosition trainPosition)
    {
        var result = trainPosition.IstDurchfahrt
            ? stoppingReasonPass
            : stoppingReasonStop;

        yield return result;
    }

    private TrainPathKeyTimetableVersion GetTimetableVersionKey()
    {
        var result = new TrainPathKeyTimetableVersion
        {
            @ref = timetableVersion?.id,
        };

        return result;
    }

    private TrainPathKey GetTrainPathKey(IEnumerable<TrainRun> trainRuns,
        TrainPathKeyTimetableVersion timetableVersionKey)
    {
        var relevant = trainRuns.First();
        var trainPathId = $"{relevant.ZugId}_{sessionKey}";

        var result = new TrainPathKey
        {
            infrastructureManager = infrastructureManager,
            timetableVersion = timetableVersionKey,
            trainPathId = trainPathId,
        };

        return result;
    }

    private IEnumerable<TrainPath> GetTrainPaths(IEnumerable<TrainRun> trainRuns, HashSet<string> locations)
    {
        var timetableVersionKey = GetTimetableVersionKey();

        var trainGroups = trainRuns
            .GroupBy(m => m.Zugnummer).ToArray();

        foreach (var trainGroup in trainGroups)
        {
            var trainPathKey = GetTrainPathKey(
                trainRuns: trainGroup,
                timetableVersionKey: timetableVersionKey);

            var trainPathVariants = GetTrainPathVariants(
                trainRuns: trainGroup,
                locations: locations).ToArray();

            var result = new TrainPath
            {
                importValidityFrame = timetableVersion?.validity.AsArray(),
                infrastructureManagerTrainPathId = trainGroup.Key.ToString(CultureInfo.InvariantCulture),
                trainPathKey = trainPathKey,
                trainPathVariants = trainPathVariants,
            };

            yield return result;
        }
    }

    private IEnumerable<TrainPathStop> GetTrainPathStops(TrainRun trainRun, HashSet<string> locations)
    {
        var relevants = trainRun.Positions
            .Where(p => locations.Count == 0
                || (p.Betriebsstelle is not null && locations.Contains(p.Betriebsstelle))).ToArray();

        var itinerarySegmentAttributes = trainRun.GetItinerarySegmentAttributes();

        foreach (var relevant in relevants)
        {
            var arrivalSpecified = relevant.Ankunft.HasValue
                && relevant != relevants[0];

            var departureSpecified = relevant.Abfahrt.HasValue
                && relevant != relevants[^1];

            var times = new Times
            {
                operationalArrivalTime = relevant.Ankunft ?? default,
                operationalArrivalTimeTextSpecified = arrivalSpecified,
                operationalDepartureTime = relevant.Abfahrt ?? default,
                operationalDepartureTimeTextSpecified = departureSpecified,
            };

            var stoppingReasons = GetStoppingReasons(relevant).ToArray();

            var arrivalTrack = arrivalSpecified
                ? relevant.Gleis?.ToString()
                : default;

            var departureTrack = departureSpecified
                ? relevant.Gleis?.ToString()
                : default;

            var result = new TrainPathStop
            {
                arrivalTrack = arrivalTrack,
                departureTrack = departureTrack,
                running = !relevant.VerkehrNicht,
                runningSpecified = true,
                stoppingReasons = stoppingReasons,
                stopPoint = relevant.GetStopPoint(),
                times = times,
                itinerarySegmentAttributes = itinerarySegmentAttributes,
            };

            yield return result;
        }
    }

    private IEnumerable<TrainPathVariant> GetTrainPathVariants(IEnumerable<TrainRun> trainRuns,
        HashSet<string> locations)
    {
        foreach (var trainRun in trainRuns)
        {
            var trainPathItinerary = GetTrainPathStops(
                trainRun: trainRun,
                locations: locations).ToArray();

            var state = trainPathItinerary.Any(i => i.running)
                ? trainRun.IstGeaendert ? trainPathStateAltered : trainPathStateRun
                : trainPathStateCancelled;

            var result = new TrainPathVariant
            {
                orderingTransportationCompany = orderingTransportationCompany,
                state = state,
                trainDescription = trainRun.Bemerkungen,
                trainPathItinerary = trainPathItinerary,
                validity = timetableVersion?.validity.AsArray(),
            };

            yield return result;
        }
    }

    #endregion Private Methods
}
