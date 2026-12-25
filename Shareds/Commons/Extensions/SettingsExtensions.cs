using System;
using System.Data.Common;
using System.IO;
using System.Reflection;
using EBuEf2IVU.Shareds.Commons.Enums;
using EBuEf2IVU.Shareds.Commons.Settings;
using Microsoft.Extensions.Configuration;
using StringExtensions;

namespace EBuEf2IVU.Shareds.Commons.Extensions;

public static class SettingsExtensions
{
    #region Public Fields

    public const string SettingsFileName = "ebuef2ivu-settings.xml";

    #endregion Public Fields

    #region Private Fields

    private static readonly string[] passwordSynonyms = ["Pwd"];
    private static readonly string[] userSynonyms = ["User ID", "Username", "User", "User Name"];

    #endregion Private Fields

    #region Public Methods

    public static string? GetDBConnectionString(this EBuEfDBConnectorSettings? settings)
    {
        var server = Environment.GetEnvironmentVariable(EBuEfDBConnectorSettings.EnvironmentDBHost);
        var database = Environment.GetEnvironmentVariable(EBuEfDBConnectorSettings.EnvironmentDBName);
        var uid = Environment.GetEnvironmentVariable(EBuEfDBConnectorSettings.EnvironmentDBUser);
        var password = Environment.GetEnvironmentVariable(EBuEfDBConnectorSettings.EnvironmentDBPassword);

        var result = settings?.ConnectionString;

        if (!server.IsEmpty()
            && !database.IsEmpty()
            && !uid.IsEmpty()
            && !password.IsEmpty())
        {
            var builder = new DbConnectionStringBuilder
            {
                { "SERVER", server },
                { "DATABASE", database },
                { "UID", uid },
                { "PASSWORD", password },
                { "SslMode", "none" },
            };

            result = builder.ConnectionString;
        }
        else if (!uid.IsEmpty()
            || !password.IsEmpty())
        {
            var builder = new DbConnectionStringBuilder
            {
                ConnectionString = result,
            };

            builder.SetCredential(
                value: uid,
                key: "UID",
                synonyms: userSynonyms);
            builder.SetCredential(
                value: password,
                key: "PASSWORD",
                synonyms: passwordSynonyms);

            result = builder.ConnectionString;
        }

        return result;
    }

    public static string? GetIVUAppServerHost<T>(this T? settings)
        where T : ConnectorIVUBase
    {
        var result = Environment.GetEnvironmentVariable(ConnectorIVUBase.EnvironmentHost);

        if (result.IsEmpty())
        {
            result = settings?.Host;
        }

        return result;
    }

    public static string? GetIVUAppServerPassword<T>(this T? settings)
        where T : ConnectorIVUBase
    {
        var result = Environment.GetEnvironmentVariable(ConnectorIVUBase.EnvironmentPassword);

        if (result.IsEmpty())
        {
            result = settings?.Password;
        }

        return result;
    }

    public static int GetIVUAppServerPort<T>(this T? settings)
        where T : ConnectorIVUBase
    {
        var result = default(int?);

        if (int.TryParse(
            s: Environment.GetEnvironmentVariable(ConnectorIVUBase.EnvironmentPort),
            result: out var value))
        {
            result = value;
        }

        if (!result.HasValue)
        {
            result = settings?.Port;
        }

        return result ?? ConnectorIVUBase.IVUAppServerPortDefault;
    }

    public static string? GetIVUAppServerUser<T>(this T? settings)
        where T : ConnectorIVUBase
    {
        var result = Environment.GetEnvironmentVariable(ConnectorIVUBase.EnvironmentUser);

        if (result.IsEmpty())
        {
            result = settings?.Username;
        }

        return result;
    }

    public static string? GetIVUIFServerEndpoint(this RealtimeSenderSettings? settings)
    {
        var result = Environment.GetEnvironmentVariable(RealtimeSenderSettings.EnvironmentIVUIFEndpoint);

        if (result.IsEmpty())
        {
            result = settings?.Endpoint;
        }

        return result;
    }

    public static string? GetMCHost<T>(this T? settings, string variableName)
        where T : ConnectorEBuEfBase
    {
        var result = Environment.GetEnvironmentVariable(variableName);

        if (result.IsEmpty())
        {
            result = settings?.Host;
        }

        return result;
    }

    public static int GetMCPort<T>(this T? settings, string variableName, int defaultPort)
        where T : ConnectorEBuEfBase
    {
        var result = default(int?);

        if (int.TryParse(
            s: Environment.GetEnvironmentVariable(variableName),
            result: out var value))
        {
            result = value;
        }

        if (!result.HasValue)
        {
            result = settings?.Port;
        }

        return result ?? defaultPort;
    }

    public static string? GetMQTTHost<T>(this T? settings, string variableName)
        where T : ConnectorEBuEfBase
    {
        var result = Environment.GetEnvironmentVariable(variableName);

        if (result.IsEmpty())
        {
            result = settings?.Host;
        }

        return result;
    }

    public static int? GetMQTTPort<T>(this T? settings, string variableName)
        where T : ConnectorEBuEfBase
    {
        var result = default(int?);

        if (int.TryParse(
            s: Environment.GetEnvironmentVariable(variableName),
            result: out var value))
        {
            result = value;
        }

        if (!result.HasValue)
        {
            result = settings?.Port;
        }

        return result;
    }

    public static string? GetMQTTTopic<T>(this T? settings, string variableName)
        where T : ConnectorEBuEfBase
    {
        var result = Environment.GetEnvironmentVariable(variableName);

        if (result.IsEmpty())
        {
            result = settings?.Topic;
        }

        return result;
    }

    public static T GetRequiredSettings<T>(this IConfiguration configuration, string sectionName)
        where T : class
    {
        var result = configuration.GetSection(sectionName).Get<T>()
            ?? throw new ApplicationException($"The settings section '{sectionName}' is missing.");

        return result;
    }

    public static ServiceType? GetServiceType(this CommandLineArgs? args)
    {
        var result = default(ServiceType?);

        var value = Environment.GetEnvironmentVariable(CommandLineArgs.EnvironmentServiceType);

        if (!value.IsEmpty()
            && Enum.TryParse<ServiceType>(
                value: value,
                ignoreCase: true,
                result: out var parsed))
        {
            result = parsed;
        }

        if (!result.HasValue
            && args != default)
        {
            result = args.ServiceType;
        }

        if (!result.HasValue)
        {
            throw new ApplicationException("The service type is missing.");
        }

        return result;
    }

    public static string GetSettingsPath(this CommandLineArgs? args)
    {
        var path = default(string);

        if (!Environment.GetEnvironmentVariable(CommandLineArgs.EnvironmentSettingsPath).IsEmpty())
        {
            path = Environment.GetEnvironmentVariable(CommandLineArgs.EnvironmentSettingsPath);
        }

        if (path.IsEmpty())
        {
            path = args?.SettingsPath?.IsEmpty() != false
                ? SettingsFileName
                : args.SettingsPath;
        }

        if (!File.Exists(path))
        {
            var combinedPath = Path.Combine(
                path1: Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty,
                path2: path);

            if (File.Exists(combinedPath))
            {
                path = combinedPath;
            }
        }

        if (!File.Exists(path))
        {
            throw new ApplicationException($"The settings file '{path}' cannot be found.");
        }

        var result = Path.GetFullPath(path);

        return result;
    }

    public static bool IsIVUAppServerHttps<T>(this T? settings)
        where T : ConnectorIVUBase
    {
        var result = default(bool?);

        if (bool.TryParse(
            value: Environment.GetEnvironmentVariable(ConnectorIVUBase.EnvironmentIsHttps),
            result: out var value))
        {
            result = value;
        }

        if (!result.HasValue)
        {
            result = settings?.IsHttps;
        }

        return result ?? false;
    }

    public static bool UseMulticast<T>(this T? settings, string variableName)
        where T : ConnectorEBuEfBase
    {
        var result = default(bool?);

        if (!Environment.GetEnvironmentVariable(variableName).IsEmpty())
        {
            result = Environment.GetEnvironmentVariable(variableName) ==
                ConnectorEBuEfBase.FormatMulticast;
        }

        if (!result.HasValue)
        {
            result = settings?.UseMulticast;
        }

        return result ?? false;
    }

    #endregion Public Methods

    #region Private Methods

    private static void SetCredential(this DbConnectionStringBuilder builder, string? value, string key,
        string[] synonyms)
    {
        if (!value.IsEmpty())
        {
            foreach (var synonym in synonyms)
            {
                builder.Remove(synonym);
            }

            builder[key] = value;
        }
    }

    #endregion Private Methods
}
