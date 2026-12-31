using GoldSettle.Ocr.Host;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

var configPath = ResolveConfigPath(args);
if (configPath is null)
{
    Console.Error.WriteLine("ocr-host: configuration error: --config <path> or GOLDSETTLE_OCR_CONFIG is required");
    return 2;
}

if (!OcrHostSettings.TryLoad(configPath, out var settings, out var errors) || settings is null)
{
    foreach (var error in errors)
    {
        Console.Error.WriteLine($"ocr-host: configuration error: {error}");
    }

    return 2;
}

try
{
    var app = OcrHostApp.Build(settings);
    await app.StartAsync();

    var addresses = app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()?.Addresses;
    if (addresses is null || addresses.Count == 0)
    {
        foreach (var address in app.Urls)
        {
            Console.WriteLine($"ocr-host: listening on {address}");
        }
    }
    else
    {
        foreach (var address in addresses)
        {
            Console.WriteLine($"ocr-host: listening on {address}");
        }
    }

    await Console.Out.FlushAsync();
    await app.WaitForShutdownAsync();
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ocr-host: startup failed: {ex.GetType().Name}");
    return 1;
}

static string? ResolveConfigPath(string[] args)
{
    string? path = null;
    for (var i = 0; i < args.Length; i++)
    {
        if (string.Equals(args[i], "--config", StringComparison.Ordinal))
        {
            if (i + 1 >= args.Length || path is not null)
            {
                return null;
            }

            path = args[++i];
        }
        else if (args[i].StartsWith("--config=", StringComparison.Ordinal))
        {
            if (path is not null)
            {
                return null;
            }

            path = args[i]["--config=".Length..];
        }
        else
        {
            return null;
        }
    }

    if (string.IsNullOrWhiteSpace(path))
    {
        path = Environment.GetEnvironmentVariable("GOLDSETTLE_OCR_CONFIG");
    }

    return string.IsNullOrWhiteSpace(path) ? null : path;
}