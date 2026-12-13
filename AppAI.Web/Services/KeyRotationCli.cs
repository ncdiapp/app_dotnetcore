using App.BL;

namespace AppAI.Web.Services;

// `AppAI.Web.exe --rotate-key [--dry-run]`
// Keys come from the environment, never the command line:
//   APPAI_OLD_ENCRYPTION_KEY  the key the data is encrypted with now
//   APPAI_NEW_ENCRYPTION_KEY  the key to switch to (stored values are rewritten as AES2)
// Stop the application first. `appai.ps1 rotate-key` does the backup, this call and the config update.
public static class KeyRotationCli
{
    public static bool IsRotateRequest(string[] args) =>
        args.Any(a => string.Equals(a, "--rotate-key", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        bool dryRun = args.Any(a => string.Equals(a, "--dry-run", StringComparison.OrdinalIgnoreCase));
        var result = EncryptionKeyRotationBL.Rotate(
            AppCompanyBL.AppMasterDBConnectionString,
            Environment.GetEnvironmentVariable("APPAI_OLD_ENCRYPTION_KEY") ?? "",
            Environment.GetEnvironmentVariable("APPAI_NEW_ENCRYPTION_KEY") ?? "",
            dryRun);

        foreach (var step in result.Steps)
            Console.WriteLine("  " + step);
        if (!result.Success)
        {
            Console.Error.WriteLine("Key rotation failed: " + result.ErrorMessage);
            return 1;
        }
        Console.WriteLine(dryRun ? "Dry run completed." : "Key rotation completed.");
        return 0;
    }
}
