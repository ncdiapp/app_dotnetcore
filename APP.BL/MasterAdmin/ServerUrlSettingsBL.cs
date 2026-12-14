using System;
using System.Collections.Generic;
using System.Data.SqlClient;

namespace App.BL
{
    public class ServerUrlChange
    {
        public string SetupCode { get; set; }
        public string SeededValue { get; set; }
        public string NewValue { get; set; }
    }

    // The database is seeded with URLs written for an IIS site on port 80 (http://localhost/appai). A packaged install
    // listens on its own port, so the installer rewrites them once, and only while they still hold the seeded value:
    // a value an administrator has already edited is never touched, and re-running install or upgrade is harmless.
    public static class ServerUrlSettingsBL
    {
        public const string SeededApplicationUrl = "http://localhost/appai";
        public const string SeededInternalApiUrl = "http://localhost/appai/webapi/PluginApi";

        // Returns null when the value is acceptable: an absolute http(s) address with no path, e.g. http://host:5000
        public static string ValidateBaseUrl(string url, string name)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                return $"{name} must look like http://server:5000 or https://server (no path), but was '{url}'.";
            return null;
        }

        public static List<ServerUrlChange> Plan(string publicBaseUrl, string internalBaseUrl)
        {
            var plan = new List<ServerUrlChange>();
            if (!string.IsNullOrWhiteSpace(publicBaseUrl))
                plan.Add(new ServerUrlChange { SetupCode = "ApplicationURL", SeededValue = SeededApplicationUrl,
                    NewValue = publicBaseUrl.Trim().TrimEnd('/') + "/appai" });
            if (!string.IsNullOrWhiteSpace(internalBaseUrl))
                plan.Add(new ServerUrlChange { SetupCode = "InternalApiRestEndPoint", SeededValue = SeededInternalApiUrl,
                    NewValue = internalBaseUrl.Trim().TrimEnd('/') + "/appai/webapi/PluginApi" });
            return plan;
        }

        // Returns how many settings were changed.
        public static int Apply(string connStr, IEnumerable<ServerUrlChange> plan, List<string> steps)
        {
            var changes = new List<ServerUrlChange>(plan);
            if (changes.Count == 0) return 0;
            int changed = 0;
            using (var conn = new SqlConnection(connStr))
            {
                conn.Open();
                foreach (var c in changes)
                {
                    using (var cmd = new SqlCommand(
                        "UPDATE dbo.AppSystemSetting SET SetupValue = @new WHERE SetupCode = @code AND SetupValue = @seeded", conn))
                    {
                        cmd.Parameters.AddWithValue("@new", c.NewValue);
                        cmd.Parameters.AddWithValue("@code", c.SetupCode);
                        cmd.Parameters.AddWithValue("@seeded", c.SeededValue);
                        int n = cmd.ExecuteNonQuery();
                        changed += n;
                        steps.Add(n > 0 ? $"Setting {c.SetupCode} = {c.NewValue}"
                                        : $"Setting {c.SetupCode} left as it is (already changed).");
                    }
                }
            }
            return changed;
        }
    }
}
