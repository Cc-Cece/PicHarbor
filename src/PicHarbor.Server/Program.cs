using System.Diagnostics;
using PicHarbor.Server;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;

if (PasswordHashCli.IsRequested(args))
{
    return PasswordHashCli.Run(
        Console.In,
        Console.Out,
        Console.Error,
        Environment.GetEnvironmentVariable(PasswordHashCli.PasswordEnvVar));
}

bool suppressBrowser = args.Any(a => string.Equals(a, "--no-browser", StringComparison.OrdinalIgnoreCase))
    || string.Equals(Environment.GetEnvironmentVariable("PICHARBOR_NO_BROWSER"), "1", StringComparison.Ordinal);

WebApplication app = PicHarborServerApp.Build(args);
ServerOptions options = app.Services.GetRequiredService<ServerOptions>();
string listenUrl = $"http://{options.ResolveBindHost()}:{options.Port}";

app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"PicHarbor.Server ({options.BindMode}) listening on {listenUrl}");

    if (!options.IsWideBind && !suppressBrowser)
    {
        TryOpenBrowser(listenUrl);
    }
});

app.Run();
return 0;

static void TryOpenBrowser(string url)
{
    try
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        else if (OperatingSystem.IsMacOS())
        {
            Process.Start("open", url);
        }
        else if (OperatingSystem.IsLinux())
        {
            Process.Start("xdg-open", url);
        }
    }
    catch
    {
        // Headless or browser-less host: URL is already printed to stdout.
    }
}
