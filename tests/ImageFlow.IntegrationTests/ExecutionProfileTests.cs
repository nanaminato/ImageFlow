using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageFlow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
namespace ImageFlow.IntegrationTests;

public class ExecutionProfileTests
{
    static Dictionary<string, string?> Configuration(string model = ModelCatalog.DefaultImageModel) => new()
    {
        ["Engine:Provider"] = "OpenAI", ["Engine:ProviderProfile"] = "official-test",
        ["Engine:CredentialEnvironmentVariable"] = "IMAGEFLOW_ISOLATED_TEST_KEY", ["Engine:ApiKey"] = "test-only",
        ["Engine:PromptModel"] = ModelCatalog.DefaultPromptModel, ["Engine:ImageModel"] = model,
        ["Engine:ImageSize"] = "1024x1024", ["Engine:ImageQuality"] = "medium",
        ["Engine:ImageComplexity"] = "high", ["Engine:OutputFormat"] = "png", ["Engine:MaxAttempts"] = "3"
    };

    sealed class InterceptedApi(string? imageResponse = null, Uri? endpoint = null, string credential = "test-only") : HttpMessageHandler
    {
        public ConcurrentQueue<string> Images { get; } = new();
        public ConcurrentQueue<string> Plans { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            // No socket is opened, even if the supplied URI is wrong.
            var baseUri = endpoint ?? new Uri("https://api.openai.com/v1/");
            Assert.Equal(baseUri.Host, request.RequestUri!.Host);
            Assert.Equal(credential, request.Headers.Authorization!.Parameter);
            var body = await request.Content!.ReadAsStringAsync(ct);
            string response;
            if (request.RequestUri == new Uri(baseUri, "responses"))
            {
                Plans.Enqueue(body);
                response = JsonSerializer.Serialize(new { output = new[] { new { content = new[] {
                    new { type = "output_text", text = "{\"prompts\":[\"stored seaside prompt\"]}" }
                } } } });
            }
            else
            {
                Assert.Equal(new Uri(baseUri, "images/generations"), request.RequestUri);
                Images.Enqueue(body); response = imageResponse ?? PngFixture.Response;
            }
            var result = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
            result.Headers.Add("x-request-id", "req-isolated-test"); return result;
        }
    }

    static async Task<Job> Enqueue(HttpClient client)
    {
        var planResponse = await client.PostAsJsonAsync("/api/v1/plans", new PlanRequest("seaside", 1));
        planResponse.EnsureSuccessStatusCode(); var plan = (await planResponse.Content.ReadFromJsonAsync<Plan>())!;
        var jobResponse = await client.PostAsJsonAsync("/api/v1/jobs", new JobRequest(plan.Id));
        jobResponse.EnsureSuccessStatusCode(); return (await jobResponse.Content.ReadFromJsonAsync<Job>())!;
    }
    static async Task<Job> Wait(HttpClient client, Guid id, string status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var job = (await client.GetFromJsonAsync<Job>($"/api/v1/jobs/{id}", timeout.Token))!;
            if (job.Status == status) return job;
            await Task.Delay(30, timeout.Token);
        }
    }

    [Fact]
    public async Task EditableGenerationSettingsPersistAndJobsKeepTheirSnapshot()
    {
        string path;
        Guid id;
        await using (var app = new AppFactory { Worker = false, Overrides = Configuration(), ApiHandler = new InterceptedApi() })
        {
            path = app.DataPath;
            using var client = app.CreateClient();
            var before = await Enqueue(client); id = before.Id;
            var response = await client.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(3, 0.02m,
                "gpt-image-2.5-flare", "1536x864", "xhigh", "none", MaxAttempts: 5));
            response.EnsureSuccessStatusCode();
            var view = (await response.Content.ReadFromJsonAsync<SettingsView>())!;
            Assert.True(view.EstimateConfirmed);
            Assert.Equal(5, view.MaxAttempts);
            Assert.Equal(3, view.Defaults!.MaxAttempts);
            Assert.Equal(ModelCatalog.DefaultImageModel, view.Defaults.ImageModel);
            Assert.Contains(view.ImageCapabilities!, x => x.Model == "gpt-image-2.5-sunburst");
            var after = await Enqueue(client);
            Assert.Equal("gpt-image-2.5-flare", after.Model);
            Assert.Equal("1536x864", after.ImageSize);
            Assert.Equal("none", after.ImageComplexity);
            Assert.Equal(5, after.AttemptLimit);
            var old = (await client.GetFromJsonAsync<Job>($"/api/v1/jobs/{id}"))!;
            Assert.Equal(ModelCatalog.DefaultImageModel, old.Model);
            Assert.Equal("1024x1024", old.ImageSize);
            Assert.Equal(3, old.AttemptLimit);
        }
        await using var restarted = new AppFactory { Worker = false, ExistingPath = path, Overrides = Configuration() };
        using var c = restarted.CreateClient();
        var restored = (await c.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
        Assert.Equal("gpt-image-2.5-flare", restored.ImageModel);
        Assert.Equal("1536x864", restored.ImageSize);
        Assert.Equal("xhigh", restored.ImageQuality);
        Assert.Equal(5, restored.MaxAttempts);
        using var invalid = await c.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(7, 0, MaxAttempts: 6));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Theory]
    [InlineData("gpt-image-2.5-flare", "1024x1024", "high")]
    [InlineData("gpt-image-2.6-flare", "1025x1024", "high")]
    [InlineData("gpt-image-2.6-flare", "3840x3840", "high")]
    [InlineData("undeclared-model", "1024x1024", "high")]
    public async Task InvalidGenerationSettingsAreAtomic(string model, string size, string complexity)
    {
        await using var app = new AppFactory { Worker = false, Overrides = Configuration() };
        using var client = app.CreateClient();
        var response = await client.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(7, 1, model, size, "high", complexity));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var view = (await client.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
        Assert.Equal(2, view.MaxConcurrency);
        Assert.Equal(ModelCatalog.DefaultImageModel, view.ImageModel);
        Assert.Equal(1, view.Revision);
    }

    [Fact]
    public async Task ImportedPromptsCanBeQueuedWithoutCallingThePlanningProvider()
    {
        var handler = new InterceptedApi();
        await using var app = new AppFactory { Worker = false, Overrides = Configuration(), ApiHandler = handler };
        using var client = app.CreateClient();

        using var invalid = await client.PostAsJsonAsync("/api/v1/plans/import",
            new PlanImportRequest("Imported collection", ["Valid first prompt", null]));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<Plan[]>("/api/v1/plans"))!);

        using var response = await client.PostAsJsonAsync("/api/v1/plans/import",
            new PlanImportRequest("  Imported collection  ", ["First imported prompt", "Second imported prompt"]));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var draft = (await response.Content.ReadFromJsonAsync<Plan>())!;
        var persisted = (await client.GetFromJsonAsync<Plan>(response.Headers.Location))!;
        Assert.Equal("Imported collection", persisted.Theme);
        Assert.Equal(draft.Id, persisted.Id);
        Assert.Equal(2, persisted.Prompts.Count);
        Assert.Empty((await client.GetFromJsonAsync<Job[]>("/api/v1/jobs"))!);

        var edited = persisted.Prompts.Single(prompt => prompt.Text == "First imported prompt");
        using var edit = await client.PutAsJsonAsync($"/api/v1/prompts/{edited.Id}", new EditPrompt("Edited import"));
        edit.EnsureSuccessStatusCode();
        using var queued = await client.PostAsJsonAsync("/api/v1/jobs", new JobRequest(draft.Id));
        queued.EnsureSuccessStatusCode();
        var job = (await queued.Content.ReadFromJsonAsync<Job>())!;
        Assert.Equal(new[] { "Edited import", "Second imported prompt" }, job.Tasks.Select(task => task.PromptText).Order());
        Assert.Empty(handler.Plans);
        Assert.Empty(handler.Images);
    }

    [Fact]
    public async Task DesktopPromptsOnceWhenMockIsExplicitlySaved()
    {
        await using var app = new AppFactory { Worker = false };
        using var scope = app.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<EngineOptions>().IsDesktop = true;
        var settings = scope.ServiceProvider.GetRequiredService<RuntimeSettingsService>();
        var gateway = scope.ServiceProvider.GetRequiredService<GatewaySettingsService>();
        Assert.Equal("FirstRun", (await settings.Get(default)).ProviderSetupReason);
        var result = await gateway.Configure(new("Mock", null, null), settings, default);
        Assert.Null(result.Value!.ProviderSetupReason);
        var db = scope.ServiceProvider.GetRequiredService<QueueDb>();
        Assert.Equal("Mock", (await db.RuntimeSettings.AsNoTracking().SingleAsync()).ProviderOverride);
    }

    [Fact]
    public async Task CleanInstallationCanEnableGatewayWithProtectedLocalCredentials()
    {
        const string key = "placeholder-key-for-isolated-test";
        var endpoint = new Uri("https://setup.example/gateway/v1/");
        var handler = new InterceptedApi(endpoint: endpoint, credential: key);
        string path;

        await using (var app = new AppFactory { Worker = false, ApiHandler = handler })
        {
            path = app.DataPath;
            using var client = app.CreateClient();
            Assert.Equal("Mock", (await client.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!.Provider);
            using var scope = app.Services.CreateScope();
            var gateway = scope.ServiceProvider.GetRequiredService<GatewaySettingsService>();
            var runtime = scope.ServiceProvider.GetRequiredService<RuntimeSettingsService>();
            Assert.Equal(FailureKind.InvalidInput, (await gateway.Configure(
                new("OpenAICompatible", endpoint.AbsoluteUri, null), runtime, CancellationToken.None)).Failure);

            var result = await gateway.Configure(new("OpenAICompatible", endpoint.AbsoluteUri, key), runtime, CancellationToken.None);
            var configured = Assert.IsType<SettingsView>(result.Value);
            Assert.Equal("OpenAICompatible", configured.Provider);
            Assert.Contains("gpt-6.1-terra", configured.PromptModels!);
            Assert.Equal(endpoint.AbsoluteUri, configured.Gateway!.BaseUrl);
            Assert.DoesNotContain(key, await client.GetStringAsync("/api/v1/settings"));
            var db = scope.ServiceProvider.GetRequiredService<QueueDb>();
            var persisted = await db.RuntimeSettings.SingleAsync();
            Assert.NotNull(persisted.LocalCredentialId);
            Assert.DoesNotContain(key, JsonSerializer.Serialize(persisted));
            var protectedFile = Assert.Single(Directory.GetFiles(Path.Combine(path, "secrets", "credentials")));
            Assert.DoesNotContain(key, await File.ReadAllTextAsync(protectedFile));
            Assert.Empty(handler.Plans);
            await Enqueue(client);
        }

        await using var restarted = new AppFactory { Worker = false, ExistingPath = path, ApiHandler = handler };
        using var afterRestart = restarted.CreateClient();
        var restored = (await afterRestart.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
        Assert.Equal("OpenAICompatible", restored.Provider);
        Assert.Equal(endpoint.AbsoluteUri, restored.Gateway!.BaseUrl);
        await Enqueue(afterRestart);
        Assert.Equal(2, handler.Plans.Count);
        Assert.Empty(handler.Images);
    }

    [Fact]
    public async Task GatewayOverridePersistsAndExistingJobsRetainTheirExecutionProfile()
    {
        var configuration = Configuration();
        configuration["Engine:Provider"] = "OpenAICompatible";
        configuration["Engine:BaseUrl"] = "https://original.example/v1";
        configuration["Engine:CompatibleCapabilities:PromptModels:0"] = ModelCatalog.DefaultPromptModel;
        configuration["Engine:CompatibleCapabilities:ImageModels:0"] = ModelCatalog.DefaultImageModel;
        configuration["Engine:CompatibleCapabilities:Sizes:0"] = "1024x1024";
        configuration["Engine:CompatibleCapabilities:Qualities:0"] = "medium";
        configuration["Engine:CompatibleCapabilities:Complexities:0"] = "high";
        configuration["Engine:CompatibleCapabilities:Formats:0"] = "png";
        var gateway = new GatewayConfiguration("https://updated.example/native/v1",
            ["gpt-6.1-terra"], ["gateway-image"]);
        var handler = new InterceptedApi(endpoint: new Uri(gateway.BaseUrl + "/"));
        string path;
        Guid oldJob;

        await using (var app = new AppFactory { Worker = false, Overrides = configuration, ApiHandler = handler })
        {
            path = app.DataPath;
            using var client = app.CreateClient();
            var initial = (await client.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
            Assert.Equal("https://original.example/v1/", initial.Gateway!.BaseUrl);
            using var draft = await client.PostAsJsonAsync("/api/v1/plans/import",
                new PlanImportRequest("Old collection", ["Old prompt"]));
            draft.EnsureSuccessStatusCode();
            var plan = (await draft.Content.ReadFromJsonAsync<Plan>())!;
            using var queued = await client.PostAsJsonAsync("/api/v1/jobs", new JobRequest(plan.Id));
            queued.EnsureSuccessStatusCode();
            oldJob = (await queued.Content.ReadFromJsonAsync<Job>())!.Id;

            using var remoteRequest = new HttpRequestMessage(HttpMethod.Put, "/api/v1/settings/gateway")
                { Content = JsonContent.Create(gateway) };
            remoteRequest.Headers.Add("Origin", "https://untrusted.example");
            using var forbidden = await client.SendAsync(remoteRequest);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

            using var scope = app.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<GatewaySettingsService>();
            var gate = scope.ServiceProvider.GetRequiredService<QueueGate>();
            gate.ActivePlanningRequests++;
            Assert.Equal(FailureKind.Conflict, (await service.Update(gateway, CancellationToken.None)).Failure);
            gate.ActivePlanningRequests--;
            Assert.Equal(FailureKind.InvalidInput, (await service.Update(gateway with
                { BaseUrl = "https://name:secret@updated.example/v1" }, CancellationToken.None)).Failure);
            Assert.NotNull((await service.Update(gateway, CancellationToken.None)).Value);

            var changed = (await client.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
            Assert.Equal("gpt-6.1-terra", changed.PromptModel);
            Assert.Equal("gateway-image", changed.ImageModel);
            var next = await Enqueue(client);
            Assert.Equal("https://updated.example/native/v1/", next.Endpoint);
            Assert.Equal("gateway-image", next.Model);
        }

        await using var restarted = new AppFactory { Worker = false, ExistingPath = path, Overrides = configuration, ApiHandler = handler };
        using var restoredClient = restarted.CreateClient();
        var restored = (await restoredClient.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
        Assert.Equal("https://updated.example/native/v1/", restored.Gateway!.BaseUrl);
        Assert.Equal(gateway.PromptModels, restored.PromptModels);
        var original = (await restoredClient.GetFromJsonAsync<Job>($"/api/v1/jobs/{oldJob}"))!;
        Assert.Equal("https://original.example/v1/", original.Endpoint);
        Assert.Equal(ModelCatalog.DefaultImageModel, original.Model);
        await Enqueue(restoredClient);
        Assert.Equal(2, handler.Plans.Count);
        Assert.All(handler.Plans, request =>
        {
            using var body = JsonDocument.Parse(request);
            Assert.Equal("gpt-6.1-terra", body.RootElement.GetProperty("model").GetString());
        });
        Assert.Empty(handler.Images);
    }

    [Fact]
    public async Task SelectedPromptModelPersistsAndIsUsedForNewPlanningRequests()
    {
        const string selected = "gpt-6.1-terra";
        var handler = new InterceptedApi();
        string path;
        await using (var app = new AppFactory { Worker = false, Overrides = Configuration(), ApiHandler = handler })
        {
            path = app.DataPath;
            using var client = app.CreateClient();
            var initial = (await client.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
            Assert.Equal(ModelCatalog.DefaultPromptModel, initial.PromptModel);
            Assert.Contains(selected, initial.PromptModels!);
            Assert.Contains("gpt-6.3-astra", initial.PromptModels!);

            using var invalid = await client.PutAsJsonAsync("/api/v1/settings",
                new SettingsUpdate(7, 0, PromptModel: "undeclared-planner"));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal(initial.Revision, (await client.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!.Revision);

            using var saved = await client.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(2, 0, PromptModel: selected));
            saved.EnsureSuccessStatusCode();
            using var otherSettings = await client.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(3, 0));
            otherSettings.EnsureSuccessStatusCode();
            var job = await Enqueue(client);
            Assert.Equal(initial.ImageModel, job.Model);
        }

        await using var restarted = new AppFactory { Worker = false, ExistingPath = path, Overrides = Configuration(), ApiHandler = handler };
        using var afterRestart = restarted.CreateClient();
        var restored = (await afterRestart.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!;
        Assert.Equal(selected, restored.PromptModel);
        await Enqueue(afterRestart);
        Assert.Equal(2, handler.Plans.Count);
        Assert.All(handler.Plans, request =>
        {
            using var body = JsonDocument.Parse(request);
            Assert.Equal(selected, body.RootElement.GetProperty("model").GetString());
        });
        Assert.Empty(handler.Images);
    }

    [Fact]
    public async Task Image25OmitsUnsupportedComplexityOnWire()
    {
        var handler = new InterceptedApi();
        await using var app = new AppFactory { Overrides = Configuration(), ApiHandler = handler };
        using var client = app.CreateClient();
        (await client.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(2, 0, "gpt-image-2.5-sunburst", "1024x1536", "high", "none"))).EnsureSuccessStatusCode();
        var job = await Enqueue(client);
        await Wait(client, job.Id, "Completed");
        using var body = JsonDocument.Parse(Assert.Single(handler.Images));
        Assert.Equal("gpt-image-2.5-sunburst", body.RootElement.GetProperty("model").GetString());
        Assert.Equal("1024x1536", body.RootElement.GetProperty("size").GetString());
        Assert.False(body.RootElement.TryGetProperty("complexity", out _));
    }

    [Fact]
    public async Task OfficialPlanToPngPersistsExactRequestUsageAndRequestId()
    {
        var handler = new InterceptedApi();
        await using var app = new AppFactory { Overrides = Configuration(), ApiHandler = handler };
        using var client = app.CreateClient();
        var job = await Enqueue(client); job = await Wait(client, job.Id, "Completed");
        var task = Assert.Single(job.Tasks); var attempt = Assert.Single(task.Attempts);
        Assert.Equal(ModelCatalog.DefaultImageModel, job.Model);
        Assert.Equal("medium", job.ImageQuality); Assert.Equal("high", job.ImageComplexity);
        Assert.Equal("https://api.openai.com/v1/", job.Endpoint); Assert.Equal(3, job.AttemptLimit);
        Assert.Equal("req-isolated-test", attempt.RequestId); Assert.Equal(job.Model, attempt.Model);
        Assert.Contains("42", attempt.UsageJson); Assert.Equal("Retained", attempt.CostDisposition);
        var response = await client.GetAsync($"/api/v1/images/{task.Id}"); response.EnsureSuccessStatusCode();
        Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
        PngFixture.AssertDecodable(await response.Content.ReadAsByteArrayAsync());
        PngFixture.AssertDecodable(await File.ReadAllBytesAsync(task.ImagePath!));
        using var body = JsonDocument.Parse(Assert.Single(handler.Images));
        Assert.Equal(job.Model, body.RootElement.GetProperty("model").GetString());
        Assert.Equal("stored seaside prompt", body.RootElement.GetProperty("prompt").GetString());
        Assert.Equal(job.ImageSize, body.RootElement.GetProperty("size").GetString());
        Assert.Equal(job.ImageQuality, body.RootElement.GetProperty("quality").GetString());
        Assert.Equal(job.ImageComplexity, body.RootElement.GetProperty("complexity").GetString());
        Assert.Equal("png", body.RootElement.GetProperty("output_format").GetString());
        Assert.Equal(1, body.RootElement.GetProperty("n").GetInt32());
        Assert.False(body.RootElement.TryGetProperty("response_format", out _));
        using var planning = JsonDocument.Parse(Assert.Single(handler.Plans));
        Assert.Equal(ModelCatalog.DefaultPromptModel, planning.RootElement.GetProperty("model").GetString());
        Assert.Equal("json_schema", planning.RootElement.GetProperty("text").GetProperty("format").GetProperty("type").GetString());
        using var scope = app.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<QueueDb>();
        Assert.DoesNotContain("test-only", JsonSerializer.Serialize(await db.Jobs.AsNoTracking().ToListAsync()));
    }

    [Fact]
    public async Task RestartUsesSavedDefaultsUntilAnExplicitSettingsChange()
    {
        string path; Guid id;
        await using (var first = new AppFactory { Worker = false, Overrides = Configuration(), ApiHandler = new InterceptedApi() })
        {
            using var client = first.CreateClient(); path = first.DataPath;
            (await client.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(1, 0.01m))).EnsureSuccessStatusCode();
            id = (await Enqueue(client)).Id;
        }
        var updated = Configuration("gpt-image-2.6-sunburst"); updated["Engine:ImageQuality"] = "high";
        updated["Engine:ImageSize"] = "1536x1024"; updated["Engine:ImageComplexity"] = "low"; updated["Engine:MaxAttempts"] = "1";
        var handler = new InterceptedApi();
        await using var second = new AppFactory { ExistingPath = path, Overrides = updated, ApiHandler = handler };
        using var c = second.CreateClient(); var job = await Wait(c, id, "Completed");
        using var request = JsonDocument.Parse(Assert.Single(handler.Images));
        Assert.Equal(ModelCatalog.DefaultImageModel, request.RootElement.GetProperty("model").GetString());
        Assert.Equal("medium", request.RootElement.GetProperty("quality").GetString());
        Assert.Equal("1024x1024", request.RootElement.GetProperty("size").GetString());
        Assert.Equal("high", request.RootElement.GetProperty("complexity").GetString());
        Assert.Equal(3, job.AttemptLimit); Assert.Equal(0.01m, job.EstimatedExposureUsd);
        Assert.True((await c.GetFromJsonAsync<SettingsView>("/api/v1/settings"))!.EstimateConfirmed);
        var planResponse = await c.PostAsJsonAsync("/api/v1/plans", new PlanRequest("new", 1)); planResponse.EnsureSuccessStatusCode();
        var plan = (await planResponse.Content.ReadFromJsonAsync<Plan>())!;
        (await c.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(1, 0.02m, "gpt-image-2.6-sunburst", "1536x1024", "high", "low"))).EnsureSuccessStatusCode();
        var created = await c.PostAsJsonAsync("/api/v1/jobs", new JobRequest(plan.Id)); created.EnsureSuccessStatusCode();
        var newJob = (await created.Content.ReadFromJsonAsync<Job>())!;
        Assert.Equal("gpt-image-2.6-sunburst", newJob.Model); Assert.Equal(0.02m, newJob.EstimatedCostPerImageUsd);
        await Wait(c, newJob.Id, "Completed");
    }

    [Theory]
    [InlineData("Engine:ProviderProfile", "changed-profile")]
    [InlineData("Engine:CredentialEnvironmentVariable", "CHANGED_CREDENTIAL_REFERENCE")]
    public async Task ProfileChangesBlockOldPendingJobsBeforeAnyRequest(string setting, string value)
    {
        string path; Guid id;
        await using (var first = new AppFactory { Worker = false, Overrides = Configuration(), ApiHandler = new InterceptedApi() })
        { using var c = first.CreateClient(); path = first.DataPath; id = (await Enqueue(c)).Id; }
        var updated = Configuration(); updated[setting] = value; var handler = new InterceptedApi();
        await using var second = new AppFactory { ExistingPath = path, Overrides = updated, ApiHandler = handler };
        using var client = second.CreateClient(); var stopped = await Wait(client, id, "NeedsAttention");
        Assert.Equal("ProviderConfigurationChanged", stopped.StopReason); Assert.Empty(handler.Images);
        Assert.Empty(stopped.Tasks.Single().Attempts);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/v1/jobs/{id}/resume", null)).StatusCode);
    }

    [Theory]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"data\":[{\"b64_json\":\"AQID\"}],\"usage\":{\"total_tokens\":99}}")]
    [InlineData("{\"data\":[{\"b64_json\":\"not base64\"}]}")]
    [InlineData("[]")]
    public async Task InvalidImageIsUnknownRetainsMetadataAndIsNeverResent(string response)
    {
        var handler = new InterceptedApi(response);
        await using var app = new AppFactory { Overrides = Configuration(), ApiHandler = handler };
        using var c = app.CreateClient();
        (await c.PutAsJsonAsync("/api/v1/settings", new SettingsUpdate(1, 0.01m))).EnsureSuccessStatusCode();
        var job = await Enqueue(c); job = await Wait(c, job.Id, "NeedsAttention");
        var task = Assert.Single(job.Tasks); var attempt = Assert.Single(task.Attempts);
        Assert.Equal("Unknown", task.Status); Assert.Null(task.ImagePath);
        Assert.Equal("req-isolated-test", attempt.RequestId); Assert.Equal("Uncertain", attempt.CostDisposition);
        Assert.Equal(0.01m, job.EstimatedExposureUsd); Assert.Single(handler.Images);
        if (response.Contains("99")) Assert.Contains("99", attempt.UsageJson);
        await Task.Delay(350); Assert.Single(handler.Images);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/v1/jobs/{job.Id}/resume", null)).StatusCode);
    }
}
