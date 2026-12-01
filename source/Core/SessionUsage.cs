namespace SolventiusHarness.Core;

public class ModelUsage
{
    public int Requests { get; set; }
    public long Input { get; set; }
    public long Cached { get; set; }
    public long Output { get; set; }
}

public class SessionUsage
{
    private readonly Dictionary<string, ModelUsage> _models = [];

    public IReadOnlyDictionary<string, ModelUsage> Models
    {
        get
        {
            lock (_models)
            {
                return _models.ToDictionary(m => m.Key, m => new ModelUsage { Requests = m.Value.Requests, Input = m.Value.Input, Cached = m.Value.Cached, Output = m.Value.Output });
            }
        }
    }

    public int Compactions { get; set; }

    public void Add(string? model, Usage? usage)
    {
        if (string.IsNullOrEmpty(model))
        {
            return;
        }

        lock (_models)
        {
            if (!_models.TryGetValue(model, out var total))
            {
                total = new ModelUsage();
                _models[model] = total;
            }
            total.Requests++;
            total.Input += usage?.PromptTokens ?? 0;
            total.Cached += usage?.PromptTokensDetails?.CachedTokens ?? 0;
            total.Output += usage?.CompletionTokens ?? 0;
        }
    }
}
