using System.Collections.Generic;
using EBuEf2IVU.Shareds.Commons.Models;

namespace EBuEf2IVU.Shareds.Commons.Extensions;

public static class ValidationExtensions
{
    #region Public Methods

    // Returns the JSON names of the required fields which are missing.
    public static string[] GetInvalidFields(this RealTimeMessage message)
    {
        var result = new List<string>();

        if (string.IsNullOrWhiteSpace(message.Betriebsstelle))
        {
            result.Add("betriebsstelle");
        }

        if (!message.SimulationsZeit.HasValue)
        {
            result.Add("simulationszeit");
        }

        return result.ToArray();
    }

    public static string[] GetInvalidFields(this TrainPathMessage message)
    {
        var result = new List<string>();

        if (string.IsNullOrWhiteSpace(message.Betriebsstelle))
        {
            result.Add("betriebsstelle");
        }

        if (message.ZugId <= 0)
        {
            result.Add("zug_id");
        }

        if (message.Zugnummer <= 0)
        {
            result.Add("zugnummer");
        }

        return result.ToArray();
    }

    #endregion Public Methods
}
