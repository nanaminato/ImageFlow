namespace ImageFlow;

public sealed class ProviderRouter(EngineOptions options, MockProvider mock, OpenAiProvider openAi)
    : IPromptPlanningProvider, IImageGenerationProvider
{
    public Task<string[]> PlanAsync(string theme, int count, string model, CancellationToken ct)
    {
        IPromptPlanningProvider provider = options.Effective.Provider == "Mock" ? mock : openAi;
        return provider.PlanAsync(theme, count, model, ct);
    }

    public Task<ImageResult> GenerateAsync(ImageGenerationRequest request, CancellationToken ct)
    {
        IImageGenerationProvider provider = request.Provider == "Mock" ? mock : openAi;
        return provider.GenerateAsync(request, ct);
    }
}

public interface ILocalCredentialStore
{
    string Read(Guid id);
    void Write(Guid id, string key);
    void Remove(Guid id);
}
