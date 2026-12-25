using System;
using System.Linq;

namespace EBuEf2IVU.CommonsTests;

/// <summary>
/// Sets environment variables and restores the previous values on disposal.
/// </summary>
internal sealed class EnvironmentScope
    : IDisposable
{
    #region Private Fields

    private readonly (string Name, string? Value)[] previous;

    #endregion Private Fields

    #region Public Constructors

    public EnvironmentScope(params (string Name, string? Value)[] variables)
    {
        previous = variables
            .Select(v => (v.Name, (string?)Environment.GetEnvironmentVariable(v.Name))).ToArray();

        foreach (var (name, value) in variables)
        {
            Environment.SetEnvironmentVariable(
                variable: name,
                value: value);
        }
    }

    #endregion Public Constructors

    #region Public Methods

    public void Dispose()
    {
        foreach (var (name, value) in previous)
        {
            Environment.SetEnvironmentVariable(
                variable: name,
                value: value);
        }
    }

    #endregion Public Methods
}
