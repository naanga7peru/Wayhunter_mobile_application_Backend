using Microsoft.Data.SqlClient;

namespace Wayhunter.DemoSeedRunner;

public sealed record DemoSeedOptions(
    string ConnectionString,
    string Catalog,
    string Password,
    string VoucherCode,
    string VoucherImageReference,
    string VoucherProtectionKey)
{
    public const string ConfirmationPrefix = "SEED_DEMO_DATABASE:";
    public const string FlutterE2eCatalog = "Wayhunter_E2E_FlutterBackend";
    public const string FlutterE2eConfirmationPrefix = "SEED_FLUTTER_E2E_DATABASE:";

    public static DemoSeedOptions FromEnvironment(
        IReadOnlyDictionary<string, string?> env, bool allowFlutterE2e = false)
    {
        string connection = Required(env, "WAYHUNTER_DEMO_SEED_CONNECTION");
        string catalog = Required(env, "WAYHUNTER_DEMO_SEED_DATABASE");
        string confirmation = Required(env, "WAYHUNTER_DEMO_SEED_CONFIRM");
        string password = Required(env, "WAYHUNTER_DEMO_ACCOUNT_PASSWORD");
        string voucherCode = Required(env, "WAYHUNTER_DEMO_VOUCHER_CODE");
        string image = Required(env, "WAYHUNTER_DEMO_VOUCHER_IMAGE_REFERENCE");
        string protector = Required(env, "WAYHUNTER_DEMO_VOUCHER_PROTECTION_KEY");

        if (password.Length < 8)
            throw new InvalidOperationException("Demo account password must be at least 8 characters.");
        var isFlutterE2e = string.Equals(catalog, FlutterE2eCatalog, StringComparison.Ordinal);
        if (allowFlutterE2e != isFlutterE2e)
            throw new InvalidOperationException("The Flutter E2E seed command requires exactly Wayhunter_E2E_FlutterBackend, and that catalog requires the Flutter E2E command.");
        var expectedConfirmation = (isFlutterE2e ? FlutterE2eConfirmationPrefix : ConfirmationPrefix) + catalog;
        if (confirmation != expectedConfirmation)
            throw new InvalidOperationException("Seed confirmation must exactly name the target database and seed mode.");
        if (!isFlutterE2e &&
            (catalog.Contains("official", StringComparison.OrdinalIgnoreCase) ||
             catalog.Contains("prod", StringComparison.OrdinalIgnoreCase) ||
             !catalog.StartsWith("Wayhunter_Demo_", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Seed runner permits only Wayhunter_Demo_* catalogs in demo mode; Official/production are refused.");

        var builder = new SqlConnectionStringBuilder(connection);
        if (!string.Equals(builder.InitialCatalog, catalog, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Connection catalog does not match the explicit seed database name.");
        if (!string.Equals(builder.DataSource, @"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Demo seed runner only permits the local MSSQLLocalDB instance.");
        if (!builder.IntegratedSecurity)
            throw new InvalidOperationException("Demo seed runner requires integrated authentication.");
        var allowedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Data Source", "Initial Catalog", "Integrated Security", "Trust Server Certificate", "Connect Timeout"
        };
        foreach (string key in builder.Keys.Cast<string>())
            if (builder.ShouldSerialize(key) && !allowedKeys.Contains(key))
                throw new InvalidOperationException($"Connection string option '{key}' is not allowed by the seed safety policy.");
        if (System.Uri.TryCreate(image, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https")
            throw new InvalidOperationException("Voucher image must be a protected opaque media reference, not a URL.");

        var safeConnection = new SqlConnectionStringBuilder
        {
            DataSource = builder.DataSource,
            InitialCatalog = builder.InitialCatalog,
            IntegratedSecurity = true,
            TrustServerCertificate = true,
            ConnectTimeout = 15
        };
        return new DemoSeedOptions(safeConnection.ConnectionString, catalog, password,
            voucherCode, image.Trim(), protector);
    }

    private static string Required(IReadOnlyDictionary<string, string?> env, string name) =>
        env.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : throw new InvalidOperationException($"Required environment variable {name} is missing.");
}
