namespace MovieTV.Web.Services.AI.Routing;

public enum ProviderClass { PrimaryFree, ExperimentalDev, TrialOnly, PaidOnly, LocalInference, Ineligible }

/// <summary>Where a provider may be used. Trial, paid, ineligible and blocked providers are never in a pool.</summary>
public enum AiPool { None, Local, Primary, Experimental }

/// <summary>
/// One known provider: what it is, which pool it may be in, which request classes it has been approved for, and the privacy evidence
/// behind that. This table is REVIEWED CODE. Approvals change only by a reviewed edit, never from settings or the admin dashboard.
/// Facts were read from official pages on <see cref="VerifiedOn"/>; "unknown" stays unknown.
/// </summary>
public sealed record ProviderDescriptor(
    string Id, string DisplayName, ProviderClass Class, AiPool Pool, string FreeBasis,
    bool ApprovedPublic, bool ApprovedMemberDerived, ProviderPrivacyPolicy Privacy,
    string DocsUrl, DateOnly VerifiedOn,
    string? BlockedReason = null, string? CapacityGroup = null, bool Aggregator = false, bool HasAdapter = false, string? Notes = null,
    IReadOnlyList<string>? FreeModels = null, bool Keyless = false);

public static class ProviderCatalog
{
    private static readonly DateOnly Checked = new(2026, 11, 28);
    private static readonly DateOnly Rechecked = new(2026, 12, 4);

    // The model ids each provider documented as usable without payment on the date above. The router and the settings validator accept
    // nothing else for these providers, so a typo or a paid model can never be selected. Extend only after re-reading the official pages.
    private static readonly string[] GeminiFree = { "gemini-3.5-flash-lite", "gemini-3.6-flash", "gemini-3.8-flash", "gemini-4-hydrogen" };
    private static readonly string[] GroqFree = { "openai/gpt-oss-20b", "openai/gpt-oss-120b", "qwen/qwen3.8-27b" };
    private static readonly string[] CloudflareFree = { "@cf/openai/gpt-oss-20b", "@cf/meta/llama-3.2-3b-instruct" };
    private static readonly string[] OvhFree = { "Mistral-Small-3.2-24B-Instruct-2506", "Meta-Llama-3_3-70B-Instruct", "gpt-oss-20b", "gpt-oss-120b", "Qwen3.5-9B", "Qwen3.6-27B", "gemma-4-26b-a4b" };

    /// <summary>The inventory from Stage 0. Providers without an adapter are listed so the dashboard shows them, never as operational.</summary>
    public static IReadOnlyList<ProviderDescriptor> All { get; } = new[]
    {
        new ProviderDescriptor("ollama-local", "Ollama (local, CPU)", ProviderClass.LocalInference, AiPool.Local,
            "Runs on this machine; unlimited.", true, true,
            new ProviderPrivacyPolicy(TrainingUse.No, RetentionKind.None, null, true, true, true, HumanAccess.None, "https://docs.ollama.com/faq", Checked, IsLocal: true),
            "https://docs.ollama.com/api", Checked, CapacityGroup: "local", HasAdapter: true,
            Notes: "Loopback only. Cloud (':cloud') models are rejected so prompts cannot leave the machine."),

        // Other local runtimes: free, loopback only. Approved for public-catalog requests; member-derived approval stays with Ollama
        // until a reviewer has checked these runtimes' remote-execution features.
        new ProviderDescriptor("lmstudio-local", "LM Studio (local server)", ProviderClass.LocalInference, AiPool.Local,
            "Runs on this machine; no usage charge.", true, false,
            ProviderPrivacyPolicy.Unknown with { IsLocal = true, EvidenceUrl = "https://lmstudio.ai/docs/developer/openai-compat", VerifiedOn = Rechecked },
            "https://lmstudio.ai/docs/developer/openai-compat", Rechecked, CapacityGroup: "local-lmstudio", HasAdapter: true, Keyless: true,
            Notes: "Loopback only. Name a model you have downloaded; the site never downloads one. Public-catalog requests only."),

        new ProviderDescriptor("llamacpp-local", "llama.cpp server (local)", ProviderClass.LocalInference, AiPool.Local,
            "Open-source server on this machine; no usage charge.", true, false,
            ProviderPrivacyPolicy.Unknown with { IsLocal = true, EvidenceUrl = "https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md", VerifiedOn = Rechecked },
            "https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md", Rechecked, CapacityGroup: "local-llamacpp", HasAdapter: true, Keyless: true,
            Notes: "Loopback only. Name the model the server reports. Public-catalog requests only."),

        new ProviderDescriptor("ovh-anonymous", "OVHcloud AI Endpoints (anonymous)", ProviderClass.PrimaryFree, AiPool.Primary,
            "Anonymous access without an account: documented as 2 requests/min per IP and model, but see the note.", true, false,
            ProviderPrivacyPolicy.Unknown with { EvidenceUrl = "https://docs.ovhcloud.com/en/guides/public-cloud/ai-machine-learning/ai-endpoints-capabilities", VerifiedOn = Rechecked },
            "https://docs.ovhcloud.com/en/guides/public-cloud/ai-machine-learning/ai-endpoints-getting-started", Rechecked,
            CapacityGroup: "ovh", HasAdapter: true, Keyless: true, FreeModels: OvhFree,
            Notes: "Do not rely on it: on 2026-12-04 a live reply reported a limit of 1 request per year for one address and model. The site never sends a key here (a keyed account would be billed per token). Public-catalog requests only."),

        new ProviderDescriptor("gemini-free", "Google Gemini (free tier)", ProviderClass.PrimaryFree, AiPool.Primary,
            "Free tier on named models; per-model limits not published.", true, false,
            new ProviderPrivacyPolicy(TrainingUse.Yes, RetentionKind.Unknown, EvidenceUrl: "https://ai.google.dev/gemini-api/terms", VerifiedOn: Checked),
            "https://ai.google.dev/gemini-api/docs/openai", Rechecked, CapacityGroup: "google", HasAdapter: true, FreeModels: GeminiFree,
            Notes: "Free-tier content is used to improve Google products and may be read by reviewers: public-catalog requests only. Terms require adults (18+) and Paid Services for apps offered in the EEA, Switzerland or the UK. Use a project without billing."),

        new ProviderDescriptor("groq", "Groq", ProviderClass.PrimaryFree, AiPool.Primary,
            "Free plan: 30 requests/min, 1,000/day, 8K tokens/min and 200K/day on the listed chat models (the account limits page is authoritative).", true, false,
            new ProviderPrivacyPolicy(TrainingUse.Unknown, RetentionKind.AbuseOnly, 30, true, true, true, HumanAccess.Unknown,
                "https://console.groq.com/docs/your-data", Checked),
            "https://console.groq.com/docs/rate-limits", Rechecked, CapacityGroup: "groq", HasAdapter: true, FreeModels: GroqFree,
            Notes: "Public-catalog only until the no-training commitment covers free accounts and Zero Data Retention is verified."),

        new ProviderDescriptor("cloudflare", "Cloudflare Workers AI", ProviderClass.PrimaryFree, AiPool.Primary,
            "10,000 Neurons/day free allocation (use beyond it is billed only on the Workers Paid plan).", true, false,
            new ProviderPrivacyPolicy(TrainingUse.No, RetentionKind.None, null, true, true, true, HumanAccess.Unknown,
                "https://developers.cloudflare.com/workers-ai/platform/data-usage/", Checked),
            "https://developers.cloudflare.com/workers-ai/platform/pricing/", Rechecked, CapacityGroup: "cloudflare", HasAdapter: true, FreeModels: CloudflareFree,
            Notes: "Member-derived use awaits a completed privacy and security assessment (security-inspection clause, sub-processors, exceptions, incident)."),

        new ProviderDescriptor("openrouter-free", "OpenRouter (:free models)", ProviderClass.PrimaryFree, AiPool.Primary,
            "':free' ids: 20 requests/min, 50/day (1,000 after 10 credits).", true, false,
            ProviderPrivacyPolicy.Unknown with { EvidenceUrl = "https://openrouter.ai/docs/guides/privacy/logging", VerifiedOn = Checked },
            "https://openrouter.ai/docs/api/reference/limits", Rechecked, CapacityGroup: "openrouter-shared", Aggregator: true, HasAdapter: true,
            Notes: "Aggregator: shared, not independent, capacity. Only ':free' model ids are accepted, so a typo cannot become a paid call."),

        new ProviderDescriptor("zai", "Z.ai (GLM)", ProviderClass.PrimaryFree, AiPool.None,
            "GLM-4.7-Flash, GLM-4.5-Flash and GLM-4.6V-Flash priced free; limits unknown.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://docs.z.ai/guides/overview/pricing", Checked,
            BlockedReason: "Disabled until written clarification and the full DPA/Terms review are complete."),

        new ProviderDescriptor("cohere", "Cohere (trial key)", ProviderClass.ExperimentalDev, AiPool.Experimental,
            "Trial key: 1,000 calls/month; not for production or commercial use.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://docs.cohere.com/docs/going-live", Checked, Notes: "Experimental and disabled by default."),

        new ProviderDescriptor("nvidia", "NVIDIA NIM (API catalog)", ProviderClass.ExperimentalDev, AiPool.None,
            "Free hosted endpoints for prototyping and evaluation only.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://forums.developer.nvidia.com/t/nvidia-nim-faq/300317", Checked,
            BlockedReason: "Blocked until written confirmation that a non-commercial personal project is permitted."),

        new ProviderDescriptor("sambanova", "SambaNova Cloud", ProviderClass.ExperimentalDev, AiPool.None,
            "Free tier 20 RPM / 20 RPD; models are preview, not for production.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://docs.sambanova.ai/docs/en/models/rate-limits", Rechecked,
            BlockedReason: "Blocked until written confirmation that a non-commercial personal project is permitted."),

        new ProviderDescriptor("cerebras", "Cerebras", ProviderClass.TrialOnly, AiPool.None,
            "No renewing free tier: one-time $5 trial credit, payment method required, expires after 30 days.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://inference-docs.cerebras.ai/support/rate-limits", Rechecked,
            BlockedReason: "Trial credit, and blocked until written confirmation that a non-commercial personal project is permitted."),

        new ProviderDescriptor("novita", "Novita AI", ProviderClass.TrialOnly, AiPool.None,
            "New-user voucher; amount and terms unverified.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://docs.novita.ai/guides/llm-api", Checked, BlockedReason: "Trial voucher; terms and privacy text could not be verified."),

        new ProviderDescriptor("sensenova", "SenseNova", ProviderClass.TrialOnly, AiPool.None,
            "Free public beta per a marketing page; no readable API docs.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://www.sensenova.cn/token-plan", Checked, BlockedReason: "Unverified: no official API documentation or terms could be read."),

        new ProviderDescriptor("mistral", "Mistral", ProviderClass.PaidOnly, AiPool.None, "Free mode gives no API usage; API calls need pay-as-you-go or a paid plan.", false, false,
            ProviderPrivacyPolicy.Unknown, "https://docs.mistral.ai/deployment/ai-studio/tier", Rechecked),
        new ProviderDescriptor("huggingface", "Hugging Face Inference Providers", ProviderClass.PaidOnly, AiPool.None,
            "Free accounts get no monthly credits and must buy credits.", false, false, ProviderPrivacyPolicy.Unknown,
            "https://huggingface.co/docs/inference-providers/pricing", Rechecked, CapacityGroup: "openrouter-shared", Aggregator: true),
        new ProviderDescriptor("together", "Together AI", ProviderClass.PaidOnly, AiPool.None, "No free trial; $5 minimum purchase.", false, false,
            ProviderPrivacyPolicy.Unknown, "https://www.together.ai/pricing", Checked),
        new ProviderDescriptor("fireworks", "Fireworks AI", ProviderClass.PaidOnly, AiPool.None, "Prepaid credits; no free credits found.", false, false,
            ProviderPrivacyPolicy.Unknown, "https://fireworks.ai/pricing", Checked),
        new ProviderDescriptor("deepinfra", "DeepInfra", ProviderClass.PaidOnly, AiPool.None, "Card or prepay; no free credits found.", false, false,
            ProviderPrivacyPolicy.Unknown, "https://deepinfra.com/pricing", Checked),
        new ProviderDescriptor("ollama-cloud", "Ollama Cloud", ProviderClass.PaidOnly, AiPool.None, "Pay per token for every cloud model.", false, false,
            ProviderPrivacyPolicy.Unknown, "https://ollama.com/pricing", Checked),
        new ProviderDescriptor("github-models", "GitHub Models", ProviderClass.Ineligible, AiPool.None, "Retired on July 30, 2026.", false, false,
            ProviderPrivacyPolicy.Unknown, "https://docs.github.com/en/github-models/use-github-models/prototyping-with-ai-models", Checked,
            BlockedReason: "Retired by GitHub."),
    };

    /// <summary>Structural rules every descriptor (including ones added later) must satisfy. Returns null when valid.</summary>
    public static string? Validate(ProviderDescriptor d)
    {
        if (string.IsNullOrWhiteSpace(d.Id) || d.Id.Length > 40 || d.Id.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')))
            return $"Provider id '{d.Id}' must be 1-40 lowercase letters, digits or hyphens.";
        if (d.BlockedReason is not null && d.Pool != AiPool.None) return $"{d.Id}: a blocked provider cannot be in a pool.";
        if (d.Class is ProviderClass.TrialOnly or ProviderClass.PaidOnly or ProviderClass.Ineligible && d.Pool != AiPool.None)
            return $"{d.Id}: {d.Class} providers can never be in a pool.";
        if (d.Pool == AiPool.Local && d.Class != ProviderClass.LocalInference) return $"{d.Id}: only local inference may be in the local pool.";
        if (d.Pool == AiPool.Experimental && d.Class != ProviderClass.ExperimentalDev) return $"{d.Id}: only experimental providers may be in the experimental pool.";
        if (d.Pool == AiPool.None && (d.ApprovedPublic || d.ApprovedMemberDerived)) return $"{d.Id}: a provider outside every pool cannot be approved.";
        if (d.ApprovedMemberDerived && !d.Privacy.IsLocal && d.Privacy.Training != TrainingUse.No) return $"{d.Id}: member-derived approval needs a verified no-training commitment.";
        return null;
    }
}
