using System;
using System.Collections.Generic;

namespace APP.Framework;

/// <summary>
/// Checks the settings the application cannot start without, so a bad install fails at startup with one
/// message listing everything that is missing instead of failing later with scattered runtime errors.
/// </summary>
public static class StartupConfigValidator
{
    private const string PlaceholderMarker = "CHANGE_THIS";

    /// <param name="get">Reads a configuration value by colon-separated key, or null when absent.</param>
    public static IReadOnlyList<string> FindProblems(Func<string, string?> get)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(get("ConnectionStrings:AppMasterDBConnectionString")))
            problems.Add("ConnectionStrings:AppMasterDBConnectionString is not set (the SQL Server connection string; hosted installs use the database AppMasterDB).");

        var key = get("AppConnectionStringEncryptionKey");
        if (string.IsNullOrWhiteSpace(key))
            problems.Add("AppConnectionStringEncryptionKey is not set (secret used to encrypt stored connection strings).");
        else if (key.Contains(PlaceholderMarker, StringComparison.OrdinalIgnoreCase))
            problems.Add("AppConnectionStringEncryptionKey still has the placeholder value; set a real secret.");

        return problems;
    }
}
