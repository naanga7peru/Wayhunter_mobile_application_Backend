using Wayhunter.DemoSeedRunner;

if (args.Length == 1 && args[0] is "--help" or "-h")
{
    Console.WriteLine("Explicit Wayhunter demo seed tool. It never creates a database or runs migrations.");
    Console.WriteLine("Set WAYHUNTER_DEMO_SEED_CONNECTION, WAYHUNTER_DEMO_SEED_DATABASE, WAYHUNTER_DEMO_SEED_CONFIRM=SEED_DEMO_DATABASE:<catalog>, WAYHUNTER_DEMO_ACCOUNT_PASSWORD, WAYHUNTER_DEMO_VOUCHER_CODE, WAYHUNTER_DEMO_VOUCHER_IMAGE_REFERENCE and WAYHUNTER_DEMO_VOUCHER_PROTECTION_KEY.");
    Console.WriteLine("For the existing Flutter E2E LocalDB only, use --seed-flutter-e2e with SEED_FLUTTER_E2E_DATABASE:Wayhunter_E2E_FlutterBackend as the confirmation. It preserves existing users and runs no migrations.");
    return 0;
}

if (args.Length != 1 || args[0] is not ("--seed" or "--seed-flutter-e2e"))
{
    Console.Error.WriteLine("Pass --seed to write data. No database action was taken.");
    return 2;
}

try
{
    var options = DemoSeedOptions.FromEnvironment(
        Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(x => (string)x.Key, x => x.Value?.ToString(), StringComparer.OrdinalIgnoreCase),
        allowFlutterE2e: args[0] == "--seed-flutter-e2e");
    await new DemoSeedRunnerService(options).RunAsync();
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Demo seed failed closed: {ex.Message}");
    return 1;
}
