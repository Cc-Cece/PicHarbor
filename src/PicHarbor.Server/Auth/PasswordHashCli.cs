namespace PicHarbor.Server.Auth;

/// <summary>
/// First-run CLI helper invoked via <c>PicHarbor.Server --hash-password</c>.
/// Reads the password from <c>PICHARBOR_PASSWORD</c> or stdin (never logs or writes plaintext)
/// and prints a PBKDF2-SHA256 hash to stdout.
/// </summary>
public static class PasswordHashCli
{
    public const string Flag = "--hash-password";
    public const string PasswordEnvVar = "PICHARBOR_PASSWORD";

    public static bool IsRequested(string[] args) =>
        args.Any(a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));

    public static int Run(TextReader input, TextWriter output, TextWriter error, string? envPassword = null)
    {
        string? password = !string.IsNullOrEmpty(envPassword)
            ? envPassword
            : input.ReadLine();

        if (string.IsNullOrEmpty(password))
        {
            error.WriteLine("Error: empty password. Provide a password via stdin or the PICHARBOR_PASSWORD environment variable.");
            return 1;
        }

        string hash = PasswordHasher.Hash(password);
        output.WriteLine(hash);
        return 0;
    }
}
