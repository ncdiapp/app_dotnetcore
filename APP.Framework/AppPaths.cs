using System;
using System.IO;

namespace APP.Framework;

/// <summary>
/// Where the application writes files it owns (uploads, agent memory).
/// Defaults to the application folder, the historic location, so existing installs are unchanged.
/// A packaged install sets APPAI_DATA_ROOT (or AppData:Root) to a folder outside the read-only program folder,
/// for example C:\ProgramData\AppAI\data.
/// </summary>
public static class AppPaths
{
    public const string DataRootEnvironmentVariable = "APPAI_DATA_ROOT";

    /// <summary>Data root with a trailing directory separator (same shape as AppDomain.BaseDirectory).</summary>
    public static string DataRoot
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(configured))
                configured = AppConfig.Get("AppData.Root");
            if (string.IsNullOrWhiteSpace(configured))
                return AppDomain.CurrentDomain.BaseDirectory;
            return WithTrailingSeparator(Path.GetFullPath(configured.Trim()));
        }
    }

    public static string FileRepository => Path.Combine(DataRoot, "FileRepository");

    public static string WithTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
