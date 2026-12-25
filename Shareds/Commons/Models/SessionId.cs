using System;

namespace EBuEf2IVU.Shareds.Commons.Models;

// Identifies the session for which the initial data has been sent.
public readonly record struct SessionId(string? SessionKey, DateTime IVUDatum, DayOfWeek Wochentag);
