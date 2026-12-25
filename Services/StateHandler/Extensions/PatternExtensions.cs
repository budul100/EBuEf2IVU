using System;
using System.Text.RegularExpressions;

namespace EBuEf2IVU.Services.StateHandler.Extensions;

internal static class PatternExtensions
{
    #region Public Fields

    public const string StatusRegexGroupName = "status";

    #endregion Public Fields

    #region Private Fields

    private const string StatusRegexGroupWildcard = "$";

    private static readonly TimeSpan matchTimeout = TimeSpan.FromSeconds(1);

    #endregion Private Fields

    #region Public Methods

    public static Regex GetSessionStartRegex(this string startPattern)
    {
        return new Regex(
            pattern: startPattern,
            options: RegexOptions.None,
            matchTimeout: matchTimeout);
    }

    public static Regex GetSessionStatusRegex(this string statusPattern)
    {
        // The new value cannot be created with \d!
        var correctedPattern = statusPattern.Replace(
            oldValue: StatusRegexGroupWildcard,
            newValue: $"(?<{StatusRegexGroupName}>[0-9])");

        var result = new Regex(
            pattern: correctedPattern,
            options: RegexOptions.None,
            matchTimeout: matchTimeout);

        return result;
    }

    #endregion Public Methods
}