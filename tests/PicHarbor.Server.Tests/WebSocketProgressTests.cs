using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Server.Auth;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class WebSocketProgressTests
{
    [Fact]
    public async Task WebSocketUpgrade_RejectsUnauthenticatedClient()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);

        Uri wsUri = new($"ws://{host.BaseAddress.Host}:{host.BaseAddress.Port}/api/ws/progress");
        using var ws = new ClientWebSocket();

        WebSocketException ex = await Should.ThrowAsync<WebSocketException>(() => ws.ConnectAsync(wsUri, ct));
        ex.Message.ShouldContain("401");
    }

    [Fact]
    public async Task WebSocketProgress_StreamsTaskEventsToAuthenticatedClient_AndDisconnectDoesNotCancelTask()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var releaseTask = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeEngine = new BackupTaskEndpointsTests.FakeGooglePhotosEngine(
            delay: token => releaseTask.Task.WaitAsync(token));

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<IGooglePhotosEngine>(fakeEngine)));
        using HttpClient client = host.CreateClient(out CookieContainer cookies);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        Cookie sessionCookie = cookies.GetCookies(host.BaseAddress)[SessionStore.CookieName]!;

        Uri wsUri = new($"ws://{host.BaseAddress.Host}:{host.BaseAddress.Port}/api/ws/progress");
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Cookie", $"{sessionCookie.Name}={sessionCookie.Value}");
        await ws.ConnectAsync(wsUri, ct);

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/tasks/google-photos-sync", new
        {
            libraryId = "main"
        }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string taskId = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("taskId").GetString()!;

        // Receive at least one task.progress event for this taskId.
        var buffer = new byte[4096];
        WebSocketReceiveResult recv = await ws.ReceiveAsync(buffer, ct);
        string json = Encoding.UTF8.GetString(buffer, 0, recv.Count);
        using (JsonDocument doc = JsonDocument.Parse(json))
        {
            doc.RootElement.GetProperty("type").GetString().ShouldBe("task.progress");
            doc.RootElement.GetProperty("taskId").GetString().ShouldBe(taskId);
            doc.RootElement.GetProperty("kind").GetString().ShouldBe("GooglePhotosSync");
            doc.RootElement.GetProperty("supportsPause").GetBoolean().ShouldBeFalse();
            doc.RootElement.TryGetProperty("speedBytesPerSecond", out _).ShouldBeTrue();
        }

        // Disconnect client while task is still running; task must complete unaffected.
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", ct);
        releaseTask.TrySetResult();

        JsonElement finalTask = await BackupTaskEndpointsTests.WaitForTerminalStateAsync(client, taskId, ct);
        finalTask.GetProperty("state").GetString().ShouldBe("Completed");
    }
}
