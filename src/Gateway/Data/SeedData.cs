using Gateway.Domain;

namespace Gateway.Data;

public static class SeedData
{
    public static void Apply(GatewayDb db)
    {
        if (db.Settings.Any()) return;
        db.Settings.Add(new GatewaySettings());
        db.Providers.AddRange(
            new Provider { Id = "gemini", Name = "Google Gemini", Adapter = "gemini", BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai", Priority = 10, ResetTimeZone = "America/Los_Angeles" },
            new Provider { Id = "groq", Name = "Groq", Adapter = "groq", BaseUrl = "https://api.groq.com/openai/v1", Priority = 20 },
            new Provider { Id = "nvidia", Name = "NVIDIA NIM", Adapter = "nvidia", BaseUrl = "https://integrate.api.nvidia.com/v1", Priority = 30 },
            new Provider
            {
                Id = "openrouter", Name = "OpenRouter", Adapter = "openrouter", BaseUrl = "https://openrouter.ai/api/v1", Priority = 40,
                Limits = [new(Metrics.Requests, QuotaWindows.Minute, 20, true), new(Metrics.Requests, QuotaWindows.Day, 50, true)]
            });

        List<QuotaLimit> groq =
        [
            new(Metrics.Requests, QuotaWindows.Minute, 10), new(Metrics.Requests, QuotaWindows.Day, 100),
            new(Metrics.Tokens, QuotaWindows.Minute, 8000), new(Metrics.Tokens, QuotaWindows.Day, 200_000)
        ];
        db.Deployments.AddRange(
            Model("gemini", "gemini-helium", 1_048_576, 65_536, 1.5, 7.5, vision: true, tags: ["coding", "reasoning", "balanced"]),
            Model("gemini", "gemini-4-neon", 1_048_576, 65_536, 3, 15, vision: true, free: false, tags: ["coding", "reasoning"]),
            Model("gemini", "gemini-4-carbon", 1_048_576, 65_536, 4, 20, vision: true, free: false, tags: ["coding", "reasoning"]),
            Model("groq", "openai/gpt-oss-20b", 131_072, 65_536, 0.17, 0.36, tags: ["fast"], limits: groq),
            Model("groq", "openai/gpt-oss-120b", 131_072, 65_536, 0.33, 0.71, tags: ["fast", "reasoning", "balanced"], limits: groq),
            Model("groq", "qwen/qwen3.8-27b", 131_072, 16_384, 0.8, 4, vision: true, tags: ["fast", "coding"], limits: groq),
            Model("nvidia", "nvidia/nemotron-3-ultra-550b-a55b", 1_000_000, 65_536, 0, 0, json: false, tags: ["coding", "reasoning", "balanced"]),
            Model("nvidia", "nvidia/nemotron-3.5-lightning-30b-a3b", 1_000_000, 65_536, 0, 0, json: false, tags: ["fast"]),
            Model("openrouter", "z-ai/glm-5.3:free", 1_048_576, 943_718, 0, 0, tags: ["coding", "reasoning", "balanced"]),
            Model("openrouter", "google/gemma-4-31b-it:free", 262_144, 32_768, 0, 0, vision: true, tags: ["fast"]),
            Model("openrouter", "nvidia/nemotron-3.5-super-vl:free", 1_000_000, 131_072, 0, 0, vision: true, tags: ["reasoning", "balanced"]));

        db.Aliases.AddRange(
            new ModelAlias { Name = "auto", Description = "Best eligible provider" },
            new ModelAlias { Name = "free-fast", Description = "Free, fast models", Tag = "fast", Tier = "free", Strategy = "lowest-latency" },
            new ModelAlias { Name = "free-reasoning", Description = "Free reasoning-capable models", Tag = "reasoning", Tier = "free" },
            new ModelAlias { Name = "coding", Description = "Coding-oriented models", Tag = "coding" },
            new ModelAlias { Name = "balanced", Description = "Quality and latency balance", Tag = "balanced" },
            new ModelAlias { Name = "premium", Description = "Paid models, when policy permits", Tier = "paid", Strategy = "priority" },
            new ModelAlias { Name = "gemini", Description = "Force Gemini", ProviderId = "gemini" },
            new ModelAlias { Name = "groq", Description = "Force Groq", ProviderId = "groq" },
            new ModelAlias { Name = "gpt-4o-mini", Description = "For clients with a hardcoded OpenAI model name", Tag = "fast", Tier = "free" });
        db.SaveChanges();
        AddIntelligence(db);
    }

    public static void AddIntelligence(GatewayDb db)
    {
        foreach (var (provider, model, price) in new[] { ("gemini", "gemini-embedding-001", 0.15), ("nvidia", "nvidia/nemotron-3.5-embed-1b", 0) })
            if (db.Providers.Any(p => p.Id == provider) && !db.Deployments.Any(d => d.ProviderId == provider && d.Model == model))
                db.Deployments.Add(new Deployment { ProviderId = provider, Model = model, IsFree = true, InputPrice = price, ContextWindow = 2048, Embedding = true, Streaming = false });
        if (!db.Aliases.Any(a => a.Name == "smart"))
            db.Aliases.Add(new ModelAlias { Name = "smart", Description = "Picks models suited to the kind of request", Classify = true });
        if (!db.Strategies.Any())
            db.Strategies.Add(new CustomStrategy { Name = "balanced-score", Quota = 3, Speed = 3, Cost = 2, Reliability = 3, Priority = 1 });
        db.SaveChanges();
    }

    private static Deployment Model(string provider, string model, int context, int maxOutput, double input, double output,
        bool vision = false, bool json = true, bool free = true, List<string>? tags = null, List<QuotaLimit>? limits = null) => new()
    {
        ProviderId = provider, Model = model, ContextWindow = context, MaxOutput = maxOutput, InputPrice = input, OutputPrice = output,
        Vision = vision, Json = json, IsFree = free, Tools = true, Reasoning = tags?.Contains("reasoning") ?? false,
        Tags = tags ?? [], Limits = limits?.ToList() ?? []
    };
}
