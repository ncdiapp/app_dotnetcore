using App.BL;

namespace AppAI.Web.Services;

// `AppAI.Web.exe --diagnose`: prints program version, database reachability and schema state; exit 0 when healthy.
// Also guards startup: SchemaStartupGuard.Verify refuses to run against a database of a different version.
public static class DiagnoseCli
{
    public static bool IsDiagnoseRequest(string[] args) =>
        args.Any(a => string.Equals(a, "--diagnose", StringComparison.OrdinalIgnoreCase));

    // version.txt is written next to the exe by build-release.ps1; a developer build has none.
    public static string ProgramVersion()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "version.txt");
        return File.Exists(file) ? File.ReadAllText(file).Trim() : "dev";
    }

    public static int Run()
    {
        var mode = MasterDbBootstrapBL.GetConfiguredMode();
        Console.WriteLine($"  Program version : {ProgramVersion()}");
        Console.WriteLine($"  Database mode   : {mode}");
        try
        {
            var r = SchemaCompatibilityBL.Check(AppCompanyBL.AppMasterDBConnectionString, mode);
            Console.WriteLine("  SQL connection  : OK");
            Console.WriteLine($"  Schema          : {r.State} ({r.Applied} scripts applied, {r.Pending.Count} pending, {r.Unknown.Count} unknown)");
            Console.WriteLine("  " + r.Describe());
            return r.State == SchemaState.Current ? 0 : 2;
        }
        catch (Exception ex)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(ex, "diagnose");
            Console.WriteLine("  SQL connection  : FAILED - " + ex.Message);
            return 1;
        }
    }
}

public static class SchemaStartupGuard
{
    // Self-host only: one database that this program owns. Throws with a plain message when versions do not match.
    public static void Verify()
    {
        var mode = MasterDbBootstrapBL.GetConfiguredMode();
        if (mode != AppDatabaseMode.SingleDatabase) return;
        var r = SchemaCompatibilityBL.Check(AppCompanyBL.AppMasterDBConnectionString, mode);
        if (r.State != SchemaState.Current)
            throw new InvalidOperationException("AppAI cannot start: " + r.Describe());
    }
}
