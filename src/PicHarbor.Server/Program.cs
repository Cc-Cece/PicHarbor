using PicHarbor.Server;
using PicHarbor.Server.Auth;

if (PasswordHashCli.IsRequested(args))
{
    return PasswordHashCli.Run(
        Console.In,
        Console.Out,
        Console.Error,
        Environment.GetEnvironmentVariable(PasswordHashCli.PasswordEnvVar));
}

WebApplication app = PicHarborServerApp.Build(args);
app.Run();
return 0;
