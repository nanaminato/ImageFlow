namespace ImageFlow;

// Deliberately reviewed adapter capabilities, not discovery from /models.
public sealed class CompatibleCapabilities
{
    public bool CustomDimensions { get; set; }
    public string[] PromptModels { get; set; } = [];
    public string[] ImageModels { get; set; } = [];
    public string[] Sizes { get; set; } = [];
    public string[] Qualities { get; set; } = [];
    public string[] Complexities { get; set; } = [];
    public string[] Formats { get; set; } = [];
}

public sealed record ImageCapability(string Model, string[] Sizes, string[] Qualities,
    string[] Complexities, string[] Formats, DateOnly? ShutdownDate, bool CustomDimensions = false);
public sealed record PlanningCapability(string Model, bool StructuredOutput, DateOnly? ShutdownDate);

public static class ModelCatalog
{
    public const string AdapterVersion = "images-png-v2";
    public const string DefaultPromptModel = "gpt-6-luna";
    public const string DefaultImageModel = "gpt-image-2.6-flare";
    public static IReadOnlyList<PlanningCapability> OfficialPlanners { get; } = Array.AsReadOnly(new[]
    {
        new PlanningCapability(DefaultPromptModel, true, null),
        new PlanningCapability("gpt-6.1-terra", true, null),
        new PlanningCapability("gpt-6.1-sol", true, null),
        new PlanningCapability("gpt-6.2-sol", true, null),
        new PlanningCapability("gpt-6.2-astra", true, null),
        new PlanningCapability("gpt-6.3-astra", true, null)
    });
    public static IReadOnlyList<ImageCapability> OfficialImages { get; } = Array.AsReadOnly(new[]
    {
        new ImageCapability(DefaultImageModel, ["1024x1024", "1536x1024", "1024x1536"],
            ["low", "medium", "high", "xhigh", "max"], ["low", "medium", "high"], ["png"], null, true),
        new ImageCapability("gpt-image-2.6-sunburst", ["1024x1024", "1536x1024", "1024x1536"],
            ["low", "medium", "high", "xhigh", "max"], ["low", "medium", "high"], ["png"], null, true)
    }.Concat(new[] { "gpt-image-2.5-flare", "gpt-image-2.5-sunburst" }.Select(model =>
        new ImageCapability(model, ["1024x1024", "1536x1024", "1024x1536"],
            ["low", "medium", "high", "xhigh", "max"], ["none"], ["png"], null, true))).ToArray());

    public static ImageCapability[] AvailableImages(EngineOptions options)
    {
        if (options.Provider == "Mock") return [new("mock-svg", ["768x512"], ["preview"], ["none"], ["svg"], null)];
        if (options.Provider == "OpenAI") return OfficialImages.Where(x => !(x.ShutdownDate <= DateOnly.FromDateTime(DateTime.UtcNow))).ToArray();
        var c = options.CompatibleCapabilities;
        return c.ImageModels.Select(model => new ImageCapability(model, c.Sizes, c.Qualities,
            model.StartsWith("gpt-image-2.5-") ? c.Complexities.Where(x => x == "none").ToArray() : c.Complexities.Where(x => x != "none").ToArray(), c.Formats, null, c.CustomDimensions)).ToArray();
    }

    public static string[] AvailablePromptModels(EngineOptions options) => options.Provider switch
    {
        "OpenAI" => OfficialPlanners
            .Where(x => x.StructuredOutput && !(x.ShutdownDate <= DateOnly.FromDateTime(DateTime.UtcNow)))
            .Select(x => x.Model).ToArray(),
        "OpenAICompatible" => options.CompatibleCapabilities.PromptModels
            .Where(model => !string.IsNullOrWhiteSpace(model)).Distinct().ToArray(),
        _ => []
    };

    public static void ValidatePlanner(EngineOptions options, string model)
    {
        if (!AvailablePromptModels(options).Contains(model))
            throw new InvalidOperationException("Prompt model is not declared for the Responses structured-output adapter.");
    }

    public static void ValidateImage(EngineOptions options, ImageGenerationRequest request)
    {
        if (request.AdapterVersion != AdapterVersion || request.Provider != options.Provider ||
            request.ProviderProfile != options.ProviderProfile || request.Endpoint != options.GetBaseUri().AbsoluteUri ||
            request.CredentialReference != options.CredentialEnvironmentVariable)
            throw new InvalidOperationException("Persisted execution profile does not match the configured provider endpoint/credential reference/adapter.");
        if (request.Provider == "Mock")
        {
            if (request.Model != "mock-svg" || request.Size != "768x512" || request.Quality != "preview" ||
                request.Complexity != "none" || request.OutputFormat != "svg") throw new InvalidOperationException("Unsupported Mock configuration.");
            return;
        }
        var capability = AvailableImages(options).SingleOrDefault(x => x.Model == request.Model);
        if (capability == null || capability.ShutdownDate <= DateOnly.FromDateTime(DateTime.UtcNow) ||
            !(capability.Sizes.Contains(request.Size) || capability.CustomDimensions && ValidDimensions(request.Size)) || !capability.Qualities.Contains(request.Quality) ||
            !capability.Complexities.Contains(request.Complexity) || !capability.Formats.Contains(request.OutputFormat) || request.OutputFormat != "png")
            throw new InvalidOperationException("Model/options are not supported by the declared image adapter capabilities.");
    }

    private static bool ValidDimensions(string size)
    {
        var parts = size.Split('x');
        return parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height) &&
            size == $"{width}x{height}" && width is > 0 and <= 3840 && height is > 0 and <= 3840 &&
            width % 16 == 0 && height % 16 == 0 && Math.Max(width, height) <= 3 * Math.Min(width, height) &&
            (long)width * height is >= 655360 and <= 8294400;
    }

    public static ImageGenerationRequest Request(Job job, string prompt) => new(prompt, job.Provider,
        job.ProviderProfile, job.Endpoint, job.CredentialReference, job.AdapterVersion, job.Model,
        job.ImageSize, job.ImageQuality, job.ImageComplexity, job.OutputFormat);

    public static bool CanExecute(EngineOptions options, Job job)
    {
        try { ValidateImage(options, Request(job, "")); return job.AttemptLimit is >= 1 and <= 5; }
        catch (InvalidOperationException) { return false; }
    }
}
