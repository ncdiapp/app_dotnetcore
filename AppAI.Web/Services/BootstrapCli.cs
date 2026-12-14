using App.BL;

namespace AppAI.Web.Services;

// `AppAI.Web.exe --bootstrap --company "Acme" --domain acme --admin-email a@acme.com --admin-login admin`
// Builds the database (see MasterDbBootstrapBL) and exits. The admin password is read from the
// APPAI_ADMIN_PASSWORD environment variable, never from the command line.
// Optional `--public-url http://server:5000 --internal-url http://localhost:5000` set the seeded URL settings (see ServerUrlSettingsBL).
public static class BootstrapCli
{
    public const string PasswordVariable = "APPAI_ADMIN_PASSWORD";

    public static bool IsBootstrapRequest(string[] args) =>
        args.Any(a => string.Equals(a, "--bootstrap", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        var request = new MasterBootstrapRequest
        {
            CompanyName = Option(args, "--company"),
            DomainToken = Option(args, "--domain"),
            AdminEmail = Option(args, "--admin-email"),
            AdminLoginName = Option(args, "--admin-login"),
            AdminPassword = Environment.GetEnvironmentVariable(PasswordVariable),
            PublicUrl = Option(args, "--public-url"),
            InternalUrl = Option(args, "--internal-url"),
        };

        var result = MasterDbBootstrapBL.Bootstrap(request);
        foreach (var step in result.Steps)
            Console.WriteLine("  " + step);

        if (!result.Success)
        {
            Console.Error.WriteLine("Bootstrap failed: " + result.ErrorMessage);
            return 1;
        }

        Console.WriteLine("Bootstrap completed.");
        return 0;
    }

    private static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}
