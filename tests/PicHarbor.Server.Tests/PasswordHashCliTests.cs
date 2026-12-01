using PicHarbor.Server.Auth;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class PasswordHashCliTests
{
    [Fact]
    public void Run_ReadsStdinAndProducesVerifiablePbkdf2Hash()
    {
        using var input = new StringReader("my-secret-passphrase\n");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = PasswordHashCli.Run(input, output, error);

        exitCode.ShouldBe(0);
        error.ToString().ShouldBeEmpty();
        string hash = output.ToString().Trim();
        PasswordHasher.IsValidFormat(hash).ShouldBeTrue();
        PasswordHasher.Verify("my-secret-passphrase", hash).ShouldBeTrue();
        PasswordHasher.Verify("wrong-passphrase", hash).ShouldBeFalse();
    }

    [Fact]
    public void Run_RejectsEmptyPassword()
    {
        using var input = new StringReader("");
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = PasswordHashCli.Run(input, output, error);

        exitCode.ShouldBe(1);
        output.ToString().ShouldBeEmpty();
        error.ToString().ShouldNotBeEmpty();
    }
}
