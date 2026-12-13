namespace ImageFlow;

public sealed class PromptPlanService(IPromptPlanningProvider planner, IGenerationRepository repository, QueueGate gate, RuntimeSettingsService settings)
{
    public async Task<OperationResult<Plan>> Create(string theme, int count, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(theme) || theme.Length > 2000 || count is < 1 or > 20)
            return new(Failure: FailureKind.InvalidInput, Message: "Theme required (max 2000 characters); count must be 1–20.");
        await gate.Mutex.WaitAsync(ct);
        try { gate.ActivePlanningRequests++; }
        finally { gate.Mutex.Release(); }
        try
        {
            var model = await settings.GetPromptModel(ct);
            var texts = await planner.PlanAsync(theme.Trim(), count, model, ct);
            if (texts.Length != count || texts.Distinct().Count() != count || texts.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 8000))
                return new(Failure: FailureKind.Provider, Message: "Planner returned invalid or duplicate prompts.");
            return await SavePlan(theme, texts, CancellationToken.None);
        }
        catch (ProviderFailure e) { return new(Failure: FailureKind.Provider, Message: e.Message); }
        finally
        {
            await gate.Mutex.WaitAsync(CancellationToken.None);
            try { gate.ActivePlanningRequests--; }
            finally { gate.Mutex.Release(); }
        }
    }
    public async Task<OperationResult<Plan>> Import(string? theme, string?[]? prompts, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(theme) || theme.Length > 2000)
            return new(Failure: FailureKind.InvalidInput, Message: "Theme required (max 2000 characters).");
        if (prompts == null || prompts.Length is < 1 or > 20 ||
            prompts.Any(text => string.IsNullOrWhiteSpace(text) || text.Length > 8000))
            return new(Failure: FailureKind.InvalidInput, Message: "Import requires 1–20 nonblank prompts, each at most 8000 characters.");

        await gate.Mutex.WaitAsync(ct);
        try { return await SavePlan(theme, prompts.Select(text => text!.Trim()), ct); }
        finally { gate.Mutex.Release(); }
    }

    private async Task<OperationResult<Plan>> SavePlan(string theme, IEnumerable<string> texts, CancellationToken ct)
    {
        var plan = new Plan { Theme = theme.Trim() };
        plan.Prompts = texts.Select(text => new Prompt { PlanId = plan.Id, Text = text }).ToList();
        repository.AddPlan(plan);
        await repository.SaveChanges(ct);
        return new(plan, Created: true);
    }

    public async Task<OperationResult<Prompt>> Edit(Guid id, string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000) return new(Failure: FailureKind.InvalidInput, Message: "Prompt must have 1–8000 characters.");
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var prompt = await repository.GetPrompt(id, ct);
            if (prompt == null) return new(Failure: FailureKind.NotFound);
            if (await repository.GetJobForPlan(prompt.PlanId, ct) != null) return new(Failure: FailureKind.Conflict, Message: "Queued plans are immutable; create a new plan.");
            prompt.Text = text.Trim();
            await repository.SaveChanges(ct);
            return new(prompt);
        }
        finally { gate.Mutex.Release(); }
    }
}
