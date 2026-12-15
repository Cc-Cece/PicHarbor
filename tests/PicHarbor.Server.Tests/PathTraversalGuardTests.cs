using System.Net;
using System.Text.Json;
using PicHarbor.Server.Storage;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class PathTraversalGuardTests
{
    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("2024-08/../../secret.txt")]
    [InlineData("..\\secret.txt")]
    [InlineData("%2e%2e/secret.txt")]
    [InlineData("%2e%2e%2fsecret.txt")]
    [InlineData("%252e%252e%252fsecret.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("\\Windows\\System32\\drivers\\etc\\hosts")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:secret.txt")]
    [InlineData("a\0b.jpg")]
    [InlineData("")]
    public void TryResolveInsideRoot_RejectsTraversalAndOutsidePaths(string candidate)
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-guard-root");
        SafePathGuard.TryResolveInsideRoot(root, candidate, out _).ShouldBeFalse();
    }

    [Fact]
    public void TryResolveInsideRoot_AcceptsValidRelativePathInsideRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-guard-root");
        SafePathGuard.TryResolveInsideRoot(root, "2024-08/A.JPG", out string resolved).ShouldBeTrue();
        resolved.ShouldEndWith(Path.Combine("2024-08", "A.JPG"));
    }

    [Fact]
    public async Task FileEndpoint_RejectsEncodedTraversalOverHttp()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage resp = await client.GetAsync("/api/libraries/main/files/%2e%2e%2fsecret.txt", ct);
        resp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("PATH_TRAVERSAL_REJECTED");
    }
}
