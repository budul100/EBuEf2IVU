namespace EBuEf2IVU.CommonsTests;

/// <summary>
/// Environment variables are process global, so the tests depending on them must not run in parallel.
/// </summary>
[CollectionDefinition(Name)]
public sealed class EnvironmentCollection
{
    #region Public Fields

    public const string Name = "Environment";

    #endregion Public Fields
}
