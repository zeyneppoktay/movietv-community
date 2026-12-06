namespace MovieTV.Web.Models.ViewModels;

/// <summary>What the AI Discovery pages need from the server: whether the catalog is the labelled sample, and which AI provider answers.</summary>
public record AiPageViewModel(bool IsSampleMode, string ProviderLabel, bool IsMock, bool MoodTextGoesToCloud = false);
