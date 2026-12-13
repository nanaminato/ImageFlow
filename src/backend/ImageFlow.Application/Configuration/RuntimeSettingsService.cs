namespace ImageFlow;

public sealed record SettingsUpdate(int MaxConcurrency, decimal EstimatedCostPerImageUsd, string? ImageModel = null, string? ImageSize = null,
 string? ImageQuality = null, string? ImageComplexity = null, string? PromptModel = null, int? MaxAttempts = null);
public sealed record SettingsDefaults(string PromptModel, string ImageModel, string ImageSize, string ImageQuality,
    string ImageComplexity, int MaxConcurrency, int MaxAttempts);
public sealed record SettingsView(string Provider, string PromptModel, string ImageModel, int MaxConcurrency,
 decimal EstimatedCostPerImageUsd, int Revision, bool EstimateConfirmed, string ImageSize, string ImageQuality,
 string ImageComplexity, string OutputFormat, int MaxPrompts = 20, int MaxContinuousImages = 1000, ImageCapability[]? ImageCapabilities = null, string[]? PromptModels = null, int MaxAttempts = 3, SettingsDefaults? Defaults = null, GatewayConfiguration? Gateway = null, string? ProviderSetupReason = null);
public sealed class RuntimeSettingsService(IRuntimeSettingsRepository repository, QueueGate gate, EngineOptions options)
{
    public async Task Initialize(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try
        {
            if (await repository.Get(ct) != null) return;
            repository.Add(new RuntimeSettings { MaxConcurrency = options.MaxConcurrency });
            await repository.Save(ct);
        }
        finally { gate.Mutex.Release(); }
    }
    public async Task<SettingsView> Get(CancellationToken ct) => View(await repository.Get(ct) ?? throw new InvalidOperationException("Settings not initialized."));
    public async Task<string> GetPromptModel(CancellationToken ct)
    {
        var saved = (await repository.Get(ct))?.PromptModel;
        return ResolvePromptModel(saved, options.Effective);
    }

    private static string ResolvePromptModel(string? saved, EngineOptions effective) =>
        saved != null && ModelCatalog.AvailablePromptModels(effective).Contains(saved) ? saved : effective.PromptModel;

    public async Task<OperationResult<SettingsView>> Update(SettingsUpdate update, CancellationToken ct)
    {
        if (update.MaxConcurrency is < 1 or > 8 || update.EstimatedCostPerImageUsd < 0 || update.EstimatedCostPerImageUsd > 1000 || decimal.Round(update.EstimatedCostPerImageUsd, 6) != update.EstimatedCostPerImageUsd)
            return new(Failure: FailureKind.InvalidInput, Message: "Concurrency must be 1–8; estimated USD per image must be 0–1000 with at most six decimal places.");
        if (update.MaxAttempts is < 1 or > 5)
            return new(Failure: FailureKind.InvalidInput, Message: "Maximum image attempts must be 1–5.");
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var settings = await repository.Get(ct) ?? throw new InvalidOperationException("Settings not initialized.");
            var effective = options.Effective;
            if (update.PromptModel != null && !ModelCatalog.AvailablePromptModels(effective).Contains(update.PromptModel))
                return new(Failure: FailureKind.InvalidInput, Message: "Selected prompt model is not supported by this provider profile.");
            var current = Execution(settings, effective);
            var execution = current with {
                Model = update.ImageModel ?? current.Model,
                Size = update.ImageSize ?? current.Size,
                Quality = update.ImageQuality ?? current.Quality,
                Complexity = update.ImageComplexity ?? current.Complexity
            };
            try { ModelCatalog.ValidateImage(effective, execution); }
            catch (InvalidOperationException) { return new(Failure: FailureKind.InvalidInput, Message: "Selected model, size, quality or complexity is not supported by this provider profile."); }
            if (update.PromptModel != null) settings.PromptModel = update.PromptModel;
            settings.ImageModel = execution.Model;
            settings.ImageSize = execution.Size;
            settings.ImageQuality = execution.Quality;
            settings.ImageComplexity = execution.Complexity;
            settings.MaxConcurrency = update.MaxConcurrency;
            if (update.MaxAttempts != null) settings.MaxAttempts = update.MaxAttempts;
            settings.EstimatedCostPerImageUsd = update.EstimatedCostPerImageUsd;
            settings.EstimateConfiguration = Fingerprint(execution);
            settings.Revision++;
            await repository.Save(ct);
            return new(View(settings));
        }
        finally { gate.Mutex.Release(); }
    }
    private ImageGenerationRequest Execution(RuntimeSettings settings, EngineOptions effective)
    {
        var defaults = effective.CreateImageRequest("");
        var candidate = defaults with {
            Model = settings.ImageModel ?? defaults.Model,
            Size = settings.ImageSize ?? defaults.Size,
            Quality = settings.ImageQuality ?? defaults.Quality,
            Complexity = settings.ImageComplexity ?? defaults.Complexity
        };
        if (ReferenceEquals(options, effective)) return candidate;
        try { ModelCatalog.ValidateImage(effective, candidate); return candidate; }
        catch (InvalidOperationException) { return defaults; }
    }
    public static ImageGenerationRequest Execution(SettingsView view, EngineOptions options) => options.CreateImageRequest("") with {
        Model = view.ImageModel, Size = view.ImageSize, Quality = view.ImageQuality, Complexity = view.ImageComplexity
    };
    private static string Fingerprint(ImageGenerationRequest request) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(request)));
    private SettingsView View(RuntimeSettings settings)
    {
        var effective = options.Effective;
        var execution = Execution(settings, effective);
        var promptModels = ModelCatalog.AvailablePromptModels(effective);
        var imageDefaults = effective.CreateImageRequest("");
        var defaults = new SettingsDefaults(effective.PromptModel, imageDefaults.Model, imageDefaults.Size,
            imageDefaults.Quality, imageDefaults.Complexity, effective.MaxConcurrency, effective.MaxAttempts);
        var gateway = effective.Provider == "OpenAICompatible"
            ? new GatewayConfiguration(effective.GetBaseUri().AbsoluteUri, promptModels, effective.CompatibleCapabilities.ImageModels) : null;
        string? setupReason = null;
        if (effective.Provider == "Mock")
        {
            if (settings.ProviderOverride is "OpenAI" or "OpenAICompatible") setupReason = "CredentialUnavailable";
            else if (options.IsDesktop && settings.ProviderOverride == null) setupReason = "FirstRun";
        }
        return new(effective.Provider, ResolvePromptModel(settings.PromptModel, effective), execution.Model, settings.MaxConcurrency,
            settings.EstimatedCostPerImageUsd, settings.Revision,
            settings.EstimatedCostPerImageUsd == 0 || settings.EstimateConfiguration == Fingerprint(execution),
            execution.Size, execution.Quality, execution.Complexity, execution.OutputFormat, ImageCapabilities: ModelCatalog.AvailableImages(effective), PromptModels: promptModels,
            MaxAttempts: settings.MaxAttempts ?? effective.MaxAttempts, Defaults: defaults, Gateway: gateway, ProviderSetupReason: setupReason);
    }
}
