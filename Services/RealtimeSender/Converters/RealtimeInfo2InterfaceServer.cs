using System.Linq;
using EBuEf2IVU.Services.RealtimeSender.Extensions;
using EBuEf2IVU.Services.RealtimeSender.Models;
using RealtimeSenderIS;

namespace EBuEf2IVU.Services.RealtimeSender.Converters;

internal static class RealtimeInfo2InterfaceServer
{
    #region Public Methods

    public static RealTimeInfoTO ToInterfaceServerTO(this RealtimeInfo info)
    {
        var vehicles = info.Vehicles
            .Select((number, index) => new VehicleTO
            {
                number = number,
                orientation = 0,
                position = index + 1,
                positionSpecified = true,
            }).ToArray();

        var result = new RealTimeInfoTO
        {
            classifier = info.Classifier,
            classifierSpecified = true,
            deviceId = info.DeviceId,
            division = info.Division,
            eventCode = info.EventCode,
            stopArea = info.StopArea,
            timeStamp = info.TimeStamp,
            trainCombinationComplete = vehicles.Length > 0
                ? RealtimeInfoConstants.TrainCombinationUnknown
                : RealtimeInfoConstants.TrainCombinationComplete,
            trainCombinationCompleteSpecified = true,
            tripIdentificationDate = info.TimeStamp,
            tripIdentificationDateSpecified = true,
            tripNumber = info.TripNumber,
            vehicles = vehicles,
        };

        if (!string.IsNullOrEmpty(info.Track))
        {
            result.track = info.Track;
            result.trackposition = RealtimeInfoConstants.TrackPosition;
            result.trackpositionSpecified = true;
            result.shuntingTrip = RealtimeInfoConstants.ShuntingTrip;
            result.shuntingTripSpecified = true;
        }

        return result;
    }

    #endregion Public Methods
}
