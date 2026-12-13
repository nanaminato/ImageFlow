using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ImageFlow;

public sealed record ProviderSetup(string Provider, string? BaseUrl, string? ApiKey);

public sealed class GatewaySettingsService(QueueDb db, QueueGate gate, EngineOptions options, ILocalCredentialStore credentials)
{
    public async Task Load(CancellationToken ct)
    {
        var settings = await db.RuntimeSettings.SingleAsync(ct);
        var effective = options;
        if (settings.ProviderOverride is { } provider)
        {
            try
            {
                var key = settings.LocalCredentialId is { } id ? credentials.Read(id) : null;
                effective = options.WithProvider(provider, settings.LocalCredentialId, key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                options.ApplyGateway(options.WithProvider("Mock", null, null));
                return;
            }
        }

        if (effective.Provider == "OpenAICompatible" && settings.GatewayConfigurationJson is { } json)
        {
            var gateway = JsonSerializer.Deserialize<GatewayConfiguration>(json)
                ?? throw new InvalidOperationException("Saved gateway configuration is missing.");
            effective = effective.WithGateway(gateway);
        }
        effective.Validate();
        if (!ReferenceEquals(effective, options)) options.ApplyGateway(effective);
    }

    public async Task<OperationResult<GatewayConfiguration>> Update(GatewayConfiguration input, CancellationToken ct)
    {
        if (!TryNormalizeUrl(input.BaseUrl, out var baseUrl) ||
            !ValidModels(input.PromptModels) || !ValidModels(input.ImageModels))
            return new(Failure: FailureKind.InvalidInput, Message: "Enter an HTTPS gateway URL without credentials, query or fragment, and 1–100 model IDs in each list.");

        var gateway = new GatewayConfiguration(baseUrl,
            input.PromptModels.Distinct(StringComparer.Ordinal).ToArray(),
            input.ImageModels.Distinct(StringComparer.Ordinal).ToArray());

        await gate.Mutex.WaitAsync(ct);
        try
        {
            var effective = options.Effective;
            if (effective.Provider != "OpenAICompatible")
                return new(Failure: FailureKind.Conflict, Message: "Gateway settings require the OpenAI-compatible provider.");
            if (await HasRunningRequests(ct))
                return new(Failure: FailureKind.Conflict, Message: "Wait for running requests to finish before saving the gateway.");

            var settings = await db.RuntimeSettings.SingleAsync(ct);
            var source = settings.ProviderOverride == null ? options
                : options.WithProvider(effective.Provider, settings.LocalCredentialId, effective.GetApiKey());
            EngineOptions updated;
            try { updated = source.WithGateway(gateway); }
            catch (InvalidOperationException)
            {
                return new(Failure: FailureKind.InvalidInput, Message: "The gateway lists must support valid prompt and image defaults with the configured capabilities.");
            }

            settings.GatewayConfigurationJson = JsonSerializer.Serialize(gateway);
            await Save(settings, updated, ct);
            return new(gateway);
        }
        finally { gate.Mutex.Release(); }
    }

    public async Task<OperationResult<SettingsView>> Configure(ProviderSetup setup, RuntimeSettingsService runtime, CancellationToken ct)
    {
        if (setup.Provider is not ("Mock" or "OpenAI" or "OpenAICompatible"))
            return new(Failure: FailureKind.InvalidInput, Message: "Choose a supported provider.");
        var baseUrl = "";
        if (setup.Provider == "OpenAICompatible" && !TryNormalizeUrl(setup.BaseUrl, out baseUrl))
            return new(Failure: FailureKind.InvalidInput, Message: "Enter an HTTPS gateway URL without credentials, query or fragment.");
        if (setup.Provider != "Mock" && setup.ApiKey is { Length: > 0 } key &&
            (key.Length > 4096 || key.Any(ch => ch is < '!' or > '~')))
            return new(Failure: FailureKind.InvalidInput, Message: "Enter a valid API key.");

        await gate.Mutex.WaitAsync(ct);
        try
        {
            var effective = options.Effective;
            var sameProvider = setup.Provider == effective.Provider;
            var sameEndpoint = setup.Provider != "OpenAICompatible" || effective.GetBaseUri().AbsoluteUri == baseUrl;
            var settings = await db.RuntimeSettings.SingleAsync(ct);
            if (sameProvider && sameEndpoint && string.IsNullOrEmpty(setup.ApiKey) &&
                (setup.Provider != "Mock" || settings.ProviderOverride == "Mock"))
                return new(await runtime.Get(ct));
            if (setup.Provider != "Mock" && string.IsNullOrEmpty(setup.ApiKey))
                return new(Failure: FailureKind.InvalidInput, Message: "Enter an API key to configure this provider.");

            if (await HasRunningRequests(ct))
                return new(Failure: FailureKind.Conflict, Message: "Wait for running requests to finish before saving the provider.");

            var previousCredential = settings.LocalCredentialId;
            Guid? credentialId = setup.Provider == "Mock" ? null : Guid.NewGuid();
            var updated = options.WithProvider(setup.Provider, credentialId, credentialId == null ? null : setup.ApiKey);
            GatewayConfiguration? gateway = null;
            try
            {
                if (setup.Provider == "OpenAICompatible")
                {
                    var models = sameProvider ? effective.CompatibleCapabilities : options.CompatibleCapabilities;
                    gateway = new GatewayConfiguration(baseUrl, models.PromptModels, models.ImageModels);
                    updated = updated.WithGateway(gateway);
                }
                else updated.Validate();
            }
            catch (InvalidOperationException)
            {
                return new(Failure: FailureKind.InvalidInput, Message: "The provider setup does not match the configured adapter capabilities.");
            }

            if (credentialId is { } id)
            {
                try { credentials.Write(id, setup.ApiKey!); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
                {
                    return new(Failure: FailureKind.Provider, Message: "Could not save the API key to protected local storage.");
                }
            }
            settings.ProviderOverride = setup.Provider;
            settings.LocalCredentialId = credentialId;
            settings.GatewayConfigurationJson = gateway == null ? null : JsonSerializer.Serialize(gateway);
            // After the credential is written, complete the SQLite update even if the browser disconnects.
            await Save(settings, updated, CancellationToken.None);
            if (previousCredential is { } previous) credentials.Remove(previous);
            return new(await runtime.Get(CancellationToken.None));
        }
        finally { gate.Mutex.Release(); }
    }

    private async Task Save(RuntimeSettings settings, EngineOptions updated, CancellationToken ct)
    {
        settings.Revision++;
        await db.SaveChangesAsync(ct);
        options.ApplyGateway(updated);
    }

    private async Task<bool> HasRunningRequests(CancellationToken ct) =>
        gate.ActivePlanningRequests > 0 || await db.Tasks.AnyAsync(task => task.Status == "Running", ct);

    private static bool TryNormalizeUrl(string? input, out string baseUrl)
    {
        baseUrl = "";
        if (input is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return false;
        baseUrl = uri.AbsoluteUri.TrimEnd('/') + "/";
        return true;
    }

    private static bool ValidModels(string[]? models) =>
        models is { Length: >= 1 and <= 100 } &&
        models.All(model => model is { Length: > 0 and <= 200 } &&
            !model.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)));
}
