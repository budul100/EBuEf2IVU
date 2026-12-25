using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ConverterExtensions;
using EBuEf2IVU.Services.DatabaseConnector.Contexts;
using EBuEf2IVU.Services.DatabaseConnector.Extensions;
using EBuEf2IVU.Services.DatabaseConnector.Models;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.Interfaces;
using EBuEf2IVU.Shareds.Commons.Models;
using EnumerableExtensions;
using Epoch.net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using StringExtensions;

namespace EBuEf2IVU.Services.DatabaseConnector;

public class Connector(ILogger<Connector> logger)
    : IDatabaseConnector
{
    #region Private Fields

    private const int IdSunday = 6;
    private const int SessionIdDefault = 0;

    private static readonly byte isPaused = Convert.ToByte(
        value: StateType.IsPaused,
        provider: CultureInfo.InvariantCulture);

    private static readonly byte isPreparation = Convert.ToByte(
        value: StateType.InPreparation,
        provider: CultureInfo.InvariantCulture);

    private static readonly byte isRunning = Convert.ToByte(
        value: StateType.IsRunning,
        provider: CultureInfo.InvariantCulture);

    private static readonly Regex passwordRegex = new(
        pattern: @"(?<key>\b(?:password|pwd)\s*=)[^;]*",
        options: RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeout: TimeSpan.FromSeconds(1));

    private readonly ILogger logger = logger;

    private CancellationToken cancellationToken;
    private string? connectionString;
    private AsyncRetryPolicy retryPolicy = Policy.Handle<Exception>().RetryAsync(0);

    #endregion Private Fields

    #region Private Properties

    private string ConnectionString => connectionString
        ?? throw new InvalidOperationException("The connection string of the EBuEf database is missing.");

    #endregion Private Properties

    #region Public Methods

    public Task AddRealtimeAsync(TrainLeg leg)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => SaveTrainPositionsAsync(
                leg: leg,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<bool> GetEBuEfSessionActiveAsync()
    {
        var result = retryPolicy.ExecuteAsync(
            action: QueryEBuEfSessionActiveAsync,
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<EBuEfSession?> GetEBuEfSessionAsync()
    {
        var result = retryPolicy.ExecuteAsync(
            action: QueryEBuEfSessionAsync,
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<IEnumerable<string>> GetLocationShortnamesAsync(IEnumerable<string>? locationTypes)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => QueryLocationShortnames(
                locationTypes: locationTypes,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<IEnumerable<TrainRun>> GetTrainRunsDispoAsync(int trainId, bool preferPrognosis = false)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => QueryTrainRunsDispoAsync(
                trainId: trainId,
                preferPrognosis: preferPrognosis,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<IEnumerable<TrainRun>> GetTrainRunsDispoAsync(TimeSpan minTime, TimeSpan maxTime)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => QueryTrainRunsDispoAsync(
                minTime: minTime,
                maxTime: maxTime,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<IEnumerable<TrainRun>> GetTrainRunsSessionAsync(DayOfWeek weekday, bool preferPrognosis = false)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => QueryTrainRunsSessionAsync(
                weekday: weekday,
                preferPrognosis: preferPrognosis,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<int?> GetTrainTypeIdAsync(string zuggattung)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => QueryTrainTypeId(
                zuggattung: zuggattung,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    public Task<IEnumerable<VehicleAllocation>> GetVehicleAllocationsAsync()
    {
        var result = retryPolicy.ExecuteAsync(
            action: QueryVehicleAllocationsAsync,
            cancellationToken: cancellationToken);

        return result;
    }

    public void Initialize(string? connectionString, int? retryTime, CancellationToken cancellationToken)
    {
        this.connectionString = connectionString;
        this.cancellationToken = cancellationToken;

        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug(
                "Die Datenbank wird wie folgt aufgerufen: {connectionString}",
                passwordRegex.Replace(connectionString ?? string.Empty, "${key}***"));
        }

        if (retryTime.HasValue)
        {
            retryPolicy = Policy
                .Handle<Exception>()
                .WaitAndRetryForeverAsync(
                    sleepDurationProvider: _ => TimeSpan.FromSeconds(retryTime.Value),
                    onRetry: OnRetry);
        }
        else
        {
            retryPolicy = Policy
                .Handle<Exception>()
                .RetryAsync(0);
        }
    }

    public Task SetCrewingsAsync(IEnumerable<CrewingElement> crewingElements)
    {
        var result = retryPolicy.ExecuteAsync(
            action: (queryCancellationToken) => SaveCrewingsAsync(
                crewingElements: crewingElements,
                queryCancellationToken: queryCancellationToken),
            cancellationToken: cancellationToken);

        return result;
    }

    #endregion Public Methods

    #region Private Methods

    private static int? GetTrainId(IReadOnlyDictionary<int, int> trainIds, string? zugnummer)
    {
        var result = default(int?);

        if (!zugnummer.IsEmpty()
            && trainIds.TryGetValue(
                key: zugnummer.ToInt(provider: CultureInfo.InvariantCulture),
                value: out var trainId))
        {
            result = trainId;
        }

        return result;
    }

    private async Task<IEnumerable<Besatzung>> GetCrewingsAsync(IEnumerable<CrewingElement> crewingElements,
        CancellationToken queryCancellationToken)
    {
        var result = new List<Besatzung>();

        if (crewingElements?.Any() ?? false)
        {
            var trainIds = await QueryTrainIdsAsync(
                crewingElements: crewingElements,
                queryCancellationToken: queryCancellationToken);

            foreach (var crewingElement in crewingElements)
            {
                queryCancellationToken.ThrowIfCancellationRequested();

                var trainId = GetTrainId(
                    trainIds: trainIds,
                    zugnummer: crewingElement.Zugnummer);

                if (trainId.HasValue)
                {
                    var predecessorTrainId = GetTrainId(
                        trainIds: trainIds,
                        zugnummer: crewingElement.ZugnummerVorgaenger);

                    var personalNumber = crewingElement.PersonalNummer.ToNullableInt(
                        provider: CultureInfo.InvariantCulture);

                    var besatzung = new Besatzung
                    {
                        BetriebsstelleNach = crewingElement.BetriebsstelleNach,
                        BetriebsstelleVon = crewingElement.BetriebsstelleVon,
                        Dienst = crewingElement.DienstKurzname,
                        PersonalNachname = crewingElement.PersonalNachname,
                        PersonalNummer = personalNumber,
                        VorgaengerZugId = predecessorTrainId,
                        ZugId = trainId.Value,
                    };

                    result.Add(besatzung);
                }
            }
        }

        return result;
    }

    private IEnumerable<VehicleAllocation> GetVehicleAllocations(IEnumerable<Aufstellung> aufstellungen)
    {
        if (aufstellungen.Any())
        {
            var aufstellungenGroups = aufstellungen
                .GroupBy(a => (a.Feld?.Betriebsstelle, a.Feld?.Gleis, a.Decoder, a.Zugnummer)).ToArray();

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(
                    "Es wurden {numberTrains} Züge in der Grundaufstellungen gefunden.",
                    aufstellungenGroups.Length);
            }

            foreach (var aufstellungenGroup in aufstellungenGroups)
            {
                var relevant = aufstellungenGroup.First();
                var fahrzeuge = new[] { relevant.Decoder.ToString(CultureInfo.InvariantCulture) };

                var result = new VehicleAllocation
                {
                    Betriebsstelle = relevant.Feld?.Betriebsstelle,
                    Fahrzeuge = fahrzeuge,
                    Gleis = relevant.Feld?.Gleis?.ToString(CultureInfo.InvariantCulture),
                    Zugnummer = relevant.Zugnummer?.ToString(CultureInfo.InvariantCulture),
                };

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug(
                        "Zug in Grundaufstellung: {train}",
                        relevant);
                }

                yield return result;
            }
        }
    }

    private void OnRetry(Exception exception, TimeSpan reconnection)
    {
        while (exception.InnerException != default)
        {
            exception = exception.InnerException;
        }

        if (logger.IsEnabled(LogLevel.Error))
        {
            logger.LogError(
                exception,
                "Fehler beim Verbinden mit der EBuEf-Datenbank: {message}\r\n" +
                "Die Verbindung wird in {reconnection} Sekunden wieder versucht.",
                exception.Message,
                reconnection.TotalSeconds);
        }

        if (Debugger.IsAttached)
        {
            Debugger.Break();
        }
    }

    private async Task<bool> QueryEBuEfSessionActiveAsync(CancellationToken queryCancellationToken)
    {
        var result = false;

        if (!queryCancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                "Suche in der EBuEf-DB nach dem Status der aktuellen Fahrplan-Session.");

            await using var context = new SitzungContext(ConnectionString);

            result = await context.Sitzungen
                .AsNoTracking()
                .Where(s => s.Status == isRunning)
                .AnyAsync(queryCancellationToken);
        }

        return result;
    }

    private async Task<EBuEfSession?> QueryEBuEfSessionAsync(CancellationToken queryCancellationToken)
    {
        var result = default(EBuEfSession?);

        if (!queryCancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                "Suche in der EBuEf-DB nach der aktuellen Fahrplan-Session.");

            await using var context = new SitzungContext(ConnectionString);

            var sitzung = await context.Sitzungen
                .AsNoTracking()
                .Where(s => s.Id != SessionIdDefault
                && (s.Status == isPreparation
                || s.Status == isRunning
                || s.Status == isPaused))
            .OrderByDescending(s => s.Status == isRunning)
            .ThenByDescending(s => s.Status == isPaused)
                .FirstOrDefaultAsync(queryCancellationToken);

            if (sitzung != default)
            {
                var timeshift = new TimeSpan(
                    hours: 0,
                    minutes: 0,
                    seconds: sitzung.Verschiebung);

                var realStart = sitzung.RealStartzeit
                    .ToDateTime().ToLocalTime().TimeOfDay;
                var sessionStart = sitzung.SimStartzeit
                    .ToDateTime().ToLocalTime().TimeOfDay;

                result = new EBuEfSession
                {
                    IVUDatum = sitzung.IvuDatum ?? DateTime.Today,
                    Name = sitzung.Name,
                    RealStart = realStart,
                    SessionKey = sitzung.SessionKey,
                    SessionStart = sessionStart,
                    Status = (StateType)sitzung.Status,
                    Verschiebung = timeshift,
                    Wochentag = sitzung.SimWochentag.GetWochentag(),
                };

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug(
                        "Aktuelle Fahrplan-Session gefunden: {session}",
                        result);
                }
            }
            else
            {
                logger.LogError(
                    "Es wurde keine Fahrplan-Session gefunden.");
            }
        }

        return result;
    }

    private async Task<IEnumerable<string>> QueryLocationShortnames(IEnumerable<string>? locationTypes,
        CancellationToken queryCancellationToken)
    {
        await using var context = new FahrplanpunktContext(ConnectionString);

        var types = locationTypes?.ToArray() ?? [];

        var query = context.Fahrplanpunkte
            .AsNoTracking();

        if (types.Length > 0)
        {
            query = query
                .Where(b => types.Contains(b.Art));
        }

        var result = await query
            .Select(b => b.Kurzname)
            .ToArrayAsync(queryCancellationToken);

        return result.OfType<string>().ToArray();
    }

    private async Task<IReadOnlyDictionary<int, int>> QueryTrainIdsAsync(IEnumerable<CrewingElement> crewingElements,
        CancellationToken queryCancellationToken)
    {
        var trainNumbers = crewingElements
            .SelectMany(e => new[] { e.Zugnummer, e.ZugnummerVorgaenger })
            .Where(n => !n.IsEmpty())
        .Select(n => n.ToInt(provider: CultureInfo.InvariantCulture))
            .Distinct().ToArray();

        await using var context = new ZugDispoContext(ConnectionString);

        var trains = await context.Zuege
            .AsNoTracking()
            .Where(z => trainNumbers.Contains(z.Zugnummer))
            .Select(z => new { z.Zugnummer, z.ID })
            .ToArrayAsync(queryCancellationToken);

        var result = trains
            .GroupBy(z => z.Zugnummer)
            .ToDictionary(
                keySelector: g => g.Key,
                elementSelector: g => g.Min(z => z.ID));

        return result;
    }

    private async Task<IEnumerable<TrainRun>> QueryTrainRunsDispoAsync(TimeSpan minTime, TimeSpan maxTime,
        CancellationToken queryCancellationToken)
    {
        var result = Enumerable.Empty<TrainRun>();

        if (!queryCancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                "Suche nach aktuellen Fahrplaneinträgen.");

            await using var context = new HaltDispoContext(ConnectionString);

            IEnumerable<HaltDispo> halte;

            if (minTime <= maxTime)
            {
                halte = await context.Halte
                    .AsNoTrackingWithIdentityResolution()
                    .Include(h => h.Zug).ThenInclude(z => z!.Zuggattung) // Navigation expression, EF Core handles null.
                    .Where(h => h.AbfahrtIst.HasValue || h.AbfahrtSoll.HasValue || h.AbfahrtPlan.HasValue)
                    .Where(h => (h.AbfahrtIst ?? h.AbfahrtSoll ?? h.AbfahrtPlan) >= minTime
                        && (h.AbfahrtIst ?? h.AbfahrtSoll ?? h.AbfahrtPlan) <= maxTime)
                    .ToArrayAsync(queryCancellationToken);
            }
            else
            {
                halte = await context.Halte
                    .AsNoTrackingWithIdentityResolution()
                    .Include(h => h.Zug).ThenInclude(z => z!.Zuggattung) // Navigation expression, EF Core handles null.
                    .Where(h => h.AbfahrtIst.HasValue || h.AbfahrtSoll.HasValue || h.AbfahrtPlan.HasValue)
                    .Where(h => (h.AbfahrtIst ?? h.AbfahrtSoll ?? h.AbfahrtPlan) >= minTime
                        || (h.AbfahrtIst ?? h.AbfahrtSoll ?? h.AbfahrtPlan) <= maxTime)
                    .ToArrayAsync(queryCancellationToken);
            }

            result = halte.GetTrainRuns(
                preferPrognosis: false).ToArray();
        }

        return result;
    }

    private async Task<IEnumerable<TrainRun>> QueryTrainRunsDispoAsync(int trainId, bool preferPrognosis,
        CancellationToken queryCancellationToken)
    {
        var result = Enumerable.Empty<TrainRun>();

        if (!queryCancellationToken.IsCancellationRequested)
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(
                "Suche nach Zug-ID {trainId}.",
                trainId);
            }

            await using var context = new HaltDispoContext(ConnectionString);

            var halte = await context.Halte
                .AsNoTrackingWithIdentityResolution()
                .Include(h => h.Zug).ThenInclude(z => z!.Zuggattung) // Navigation expression, EF Core handles null.
                .Where(h => h.ZugID == trainId)
                .ToArrayAsync(queryCancellationToken);

            result = halte.GetTrainRuns(
                preferPrognosis: preferPrognosis).ToArray();
        }

        return result;
    }

    private async Task<IEnumerable<TrainRun>> QueryTrainRunsSessionAsync(DayOfWeek weekday, bool preferPrognosis,
        CancellationToken queryCancellationToken)
    {
        var result = Enumerable.Empty<TrainRun>();

        if (!queryCancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                "Suche nach allen Zügen.");

            await using var context = new HaltDispoContext(ConnectionString);

            var weekdayId = weekday != DayOfWeek.Sunday
                ? (int)weekday - 1
                : IdSunday;

            // The query is translated to SQL, therefore the navigations cannot be null here.
            // Trains without bitmask are kept, the session tables only hold trains of the current session.
            var halte = await context.Halte
                .AsNoTrackingWithIdentityResolution()
                .Include(h => h.Zug).ThenInclude(z => z!.Zuggattung) // Navigation expression, EF Core handles null.
                .Where(h => h.Zug!.Bitmask == null
                    || h.Zug!.Bitmask == string.Empty
                    || h.Zug!.Bitmask.Substring(weekdayId, 1) == QueryExtensions.PositiveValue)
                .ToArrayAsync(queryCancellationToken);

            result = halte.GetTrainRuns(
                preferPrognosis: preferPrognosis).ToArray();
        }

        return result;
    }

    private async Task<int?> QueryTrainTypeId(string zuggattung, CancellationToken queryCancellationToken)
    {
        var result = default(ZugGattung);

        if (!zuggattung.IsEmpty())
        {
            await using var context = new ZugGattungContext(ConnectionString);

            result = await context.Zuggattungen.AsNoTracking().FirstOrDefaultAsync(
                predicate: g => g.Kurzname == zuggattung,
                cancellationToken: queryCancellationToken);
        }

        return result?.ID;
    }

    private async Task<IEnumerable<VehicleAllocation>> QueryVehicleAllocationsAsync(CancellationToken queryCancellationToken)
    {
        var result = Enumerable.Empty<VehicleAllocation>();

        if (!queryCancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(
                "Suche nach allen Fahrzeugen der Grundaufstellung.");

            await using var context = new AufstellungContext(ConnectionString);

            var aufstellungen = await context.Aufstellungen
                .AsNoTrackingWithIdentityResolution()
                .Include(a => a.Feld)
                .ThenInclude(f => f!.AbschnittZuFeld!) // Navigation expressions, EF Core handles null.
                .ThenInclude(z => z.Abschnitt).ToArrayAsync(queryCancellationToken);

            result = GetVehicleAllocations(aufstellungen).ToArray();
        }

        return result;
    }

    private async Task SaveCrewingsAsync(IEnumerable<CrewingElement> crewingElements, CancellationToken queryCancellationToken)
    {
        if (crewingElements?.Any() ?? false)
        {
            await using var context = new BesatzungContext(ConnectionString);

            context.Database.OpenConnection();

            var besatzungen = await GetCrewingsAsync(
                crewingElements: crewingElements,
                queryCancellationToken: queryCancellationToken);

            if (besatzungen.Any())
            {
                logger.LogDebug(
                    "Die vorhandenen Crewing-Einträge in der EBuEf-DB werden gelöscht.");

                context.Besatzungen.RemoveRange(context.Besatzungen);

                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug(
                        "Es werden {crewsNumber} Crewing-Einträge in der EBuEf-DB gespeichert.",
                        besatzungen.Count());
                }

                context.Besatzungen.AddRange(besatzungen);

                await context.SaveChangesAsync(queryCancellationToken);

                logger.LogDebug(
                    "Die Crewing-Einträge wurden gespeichert.");
            }

            context.Database.CloseConnection();
        }
    }

    private async Task SaveTrainPositionAsync(TrainLeg leg, bool istVon, CancellationToken queryCancellationToken)
    {
        if (!leg.IstPrognose)
        {
            var betriebsstelle = istVon
                ? leg.EBuEfBetriebsstelleVon
                : leg.EBuEfBetriebsstelleNach;

            if (!string.IsNullOrWhiteSpace(betriebsstelle))
            {
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    logger.LogDebug(
                        "Suche in der EBuEf-DB nach dem letzten Halt von Zug {train} in {location}.",
                        leg.Zugnummer,
                        betriebsstelle);
                }

                await using var context = new HaltDispoContext(ConnectionString);

                var halt = default(HaltDispo);

                if (int.TryParse(leg.Zugnummer, NumberStyles.None, CultureInfo.InvariantCulture, out var trainNumber))
                {
                    halt = await context.Halte
                        .Where(h => h.Betriebsstelle == betriebsstelle)
                        .Include(h => h.Zug)
                        .FirstOrDefaultAsync(
                            predicate: h => h.Zug!.Zugnummer == trainNumber, // Translated to SQL.
                            cancellationToken: queryCancellationToken);
                }

                if (halt != null)
                {
                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.LogDebug(
                            "Schreibe {positionType}-Position in Session-Fahrplan.",
                            istVon.GetName());
                    }

                    halt.GleisIst = leg.GetEBuEfGleis(istVon);

                    if (istVon)
                    {
                        halt.AbfahrtIst = leg.EBuEfZeitpunktVon;
                    }
                    else
                    {
                        halt.AnkunftIst = leg.EBuEfZeitpunktNach;
                    }

                    await context.SaveChangesAsync(queryCancellationToken);

                    logger.LogDebug(
                        "Das Update des Halts wurde gespeichert.");
                }
                else
                {
                    if (logger.IsEnabled(LogLevel.Debug))
                    {
                        logger.LogDebug(
                            "In Session-Fahrplan wurde {positionType}-Position nicht gefunden.",
                            istVon.GetName());
                    }
                }
            }
        }
    }

    private async Task SaveTrainPositionsAsync(TrainLeg leg, CancellationToken queryCancellationToken)
    {
        if (leg != null && !queryCancellationToken.IsCancellationRequested)
        {
            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.LogDebug(
                    "Suche in Session-Fahrplan nach: {leg}",
                    leg);
            }

            await SaveTrainPositionAsync(
                leg: leg,
                istVon: true,
                queryCancellationToken: queryCancellationToken);

            await SaveTrainPositionAsync(
                leg: leg,
                istVon: false,
                queryCancellationToken: queryCancellationToken);
        }
    }

    #endregion Private Methods
}
