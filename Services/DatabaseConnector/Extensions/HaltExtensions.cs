using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EBuEf2IVU.Services.DatabaseConnector.Models;
using EBuEf2IVU.Shareds.Commons.Models;
using EnumerableExtensions;

namespace EBuEf2IVU.Services.DatabaseConnector.Extensions;

internal static class HaltExtensions
{
    #region Public Methods

    public static TimeSpan? GetAbfahrt(this HaltDispo halt)
    {
        var result = halt.AbfahrtIst
            ?? halt.AbfahrtSoll
            ?? halt.AbfahrtPlan;

        return result;
    }

    public static DateTime? GetAbfahrtPath(this HaltDispo halt, bool preferPrognosis)
    {
        var prognosis = preferPrognosis
            ? halt.AbfahrtPrognose
            : default;

        var result = prognosis
            ?? halt.AbfahrtSoll
            ?? halt.AbfahrtPlan;

        return result.ToDateTime();
    }

    public static DateTime? GetAnkunftPath(this HaltDispo halt, bool preferPrognosis)
    {
        var prognosis = preferPrognosis
            ? halt.AnkunftPrognose
            : default;

        var result = prognosis
            ?? halt.AnkunftSoll
            ?? halt.AnkunftPlan;

        return result.ToDateTime();
    }

    public static IEnumerable<TrainPosition> GetTrainPositions(this IEnumerable<HaltDispo> halte,
        bool preferPrognosis)
    {
        if (halte.AnyItem())
        {
            foreach (var halt in halte)
            {
                var result = new TrainPosition
                {
                    Abfahrt = halt.GetAbfahrtPath(preferPrognosis),
                    Ankunft = halt.GetAnkunftPath(preferPrognosis),
                    Bemerkungen = halt.Bemerkungen,
                    Betriebsstelle = halt.Betriebsstelle,
                    Gleis = (halt.GleisSoll ?? halt.GleisPlan)?.ToString(CultureInfo.InvariantCulture),
                    IstDurchfahrt = halt.IstDurchfahrt,
                    VerkehrNicht = false,
                };

                yield return result;
            }
        }
    }

    public static IEnumerable<TrainRun> GetTrainRuns(this IEnumerable<HaltDispo> halte,
        bool preferPrognosis)
    {
        if (halte.AnyItem())
        {
            var halteGroups = halte
                .GroupBy(h => h.ZugID).ToArray();

            foreach (var halteGroup in halteGroups)
            {
                var ordered = halteGroup
                    .OrderBy(h => h.SortierZeit).ToArray();

                var positions = ordered.GetTrainPositions(
                    preferPrognosis: preferPrognosis).ToArray();

                var relevant = ordered[0];

                var zug = relevant.Zug
                    ?? throw new InvalidOperationException($"The train with ID {relevant.ZugID} does not exist.");

                var result = new TrainRun
                {
                    Abfahrt = relevant.GetAbfahrt(),
                    Bemerkungen = zug.Bemerkungen,
                    IstGeaendert = false,
                    Positions = positions,
                    Zuggattung = zug.Zuggattung?.Kurzname,
                    ZugId = relevant.ZugID,
                    Zugnummer = zug.Zugnummer,
                };

                yield return result;
            }
        }
    }

    #endregion Public Methods

    #region Private Methods

    private static DateTime? ToDateTime(this TimeSpan? time)
    {
        var result = default(DateTime?);

        if (time.HasValue)
        {
            result = new DateTime(time.Value.Ticks);
        }

        return result;
    }

    #endregion Private Methods
}
