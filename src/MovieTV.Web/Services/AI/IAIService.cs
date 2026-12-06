using MovieTV.Web.Models.AI;

namespace MovieTV.Web.Services.AI;

/// <summary>
/// The AI layer the rest of the app talks to (controllers depend on this interface only). Its one implementation is
/// <see cref="GuardedAIService"/>, which wraps the configured <see cref="IAIProvider"/>:
/// <list type="bullet">
/// <item>every request is validated first and invalid ones raise <see cref="AiRequestException"/>, without calling the provider;</item>
/// <item>every response is checked against the candidates that were sent: unknown ids, wrong media types, repeats and malformed
/// scores are removed, and structurally broken responses raise <see cref="AiInvalidResponseException"/>;</item>
/// <item>every response is stamped with the provider's true identity, so mock output is always labelled as such.</item>
/// </list>
/// A provider cannot implement this interface by accident: providers implement <see cref="IAIProvider"/>, and a test enforces that
/// <see cref="GuardedAIService"/> is the only <see cref="IAIService"/> in the application.
/// </summary>
public interface IAIService : IAIProvider
{
}
