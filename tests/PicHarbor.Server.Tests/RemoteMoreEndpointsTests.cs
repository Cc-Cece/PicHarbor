using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.Server.Endpoints;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class RemoteMoreEndpointsTests : IAsyncLifetime
{
    private readonly FakeRemoteMoreRuntime fakeRuntime = new();
    private ServerTestHost host = null!;

    public async ValueTask InitializeAsync()
    {
        host = await ServerTestHost.StartAsync(configureServices: services =>
        {
            services.RemoveAll<IRemoteMoreRuntime>();
            services.AddSingleton<IRemoteMoreRuntime>(fakeRuntime);
        });
    }

    public async ValueTask DisposeAsync() => await host.DisposeAsync();

    [Fact]
    public async Task MorePage_Action_Dialog_And_Feedback_RoundTripThroughRuntime()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. GET /api/remote/more
        HttpResponseMessage moreResp = await client.GetAsync("/api/remote/more", ct);
        moreResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject moreJson = JsonNode.Parse(await moreResp.Content.ReadAsStringAsync(ct))!.AsObject();
        moreJson["ok"]!.GetValue<bool>().ShouldBeTrue();
        moreJson["page"]!["title"]!.GetValue<string>().ShouldBe("More");

        // 2. POST /api/remote/action
        HttpResponseMessage actResp = await client.PostAsJsonAsync("/api/remote/action", new
        {
            action = "open_feedback",
            values = new { topic = "sync" }
        }, ct);
        actResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        fakeRuntime.LastAction.ShouldBe("action");
        fakeRuntime.LastPayload!["action"]!.GetValue<string>().ShouldBe("open_feedback");

        // 3. Dialog prepare & complete
        HttpResponseMessage prepResp = await client.PostAsJsonAsync("/api/remote/dialog/prepare", new
        {
            dialog = new { id = "notice-1", revision = 1, title = "Notice", message = "Hello" }
        }, ct);
        prepResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        fakeRuntime.LastAction.ShouldBe("dialog_prepare");

        HttpResponseMessage compResp = await client.PostAsJsonAsync("/api/remote/dialog/complete", new
        {
            dialog = new { id = "notice-1", revision = 1 },
            button = "ok"
        }, ct);
        compResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        fakeRuntime.LastAction.ShouldBe("dialog_complete");

        // 4. POST /api/remote/feedback with multipart attachment
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("{\"body\":\"test feedback\"}"), "values");
        var shotContent = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0]);
        shotContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(shotContent, "screenshot", "shot1.jpg");

        HttpResponseMessage fbResp = await client.PostAsync("/api/remote/feedback", form, ct);
        fbResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        fakeRuntime.LastAction.ShouldBe("feedback");
        fakeRuntime.LastPayload!["files"]!.AsArray().Count.ShouldBe(1);
        fakeRuntime.LastPayload["values"]!["body"]!.GetValue<string>().ShouldBe("test feedback");
    }

    private sealed class FakeRemoteMoreRuntime : IRemoteMoreRuntime
    {
        public string? LastAction { get; private set; }
        public JsonObject? LastPayload { get; private set; }

        public Task<JsonObject> CallAsync(string action, JsonObject? payload = null, CancellationToken ct = default)
        {
            LastAction = action;
            LastPayload = payload?.DeepClone().AsObject();
            return Task.FromResult(action switch
            {
                "more" => new JsonObject
                {
                    ["ok"] = true,
                    ["page"] = new JsonObject
                    {
                        ["title"] = "More",
                        ["items"] = new JsonArray()
                    }
                },
                "dialog_prepare" => new JsonObject { ["ok"] = true, ["status"] = "pending", ["dialog"] = payload?["dialog"]?.DeepClone() },
                "dialog_complete" => new JsonObject { ["ok"] = true, ["status"] = "confirmed", ["button"] = payload?["button"]?.GetValue<string>() },
                _ => new JsonObject { ["ok"] = true }
            });
        }
    }
}
