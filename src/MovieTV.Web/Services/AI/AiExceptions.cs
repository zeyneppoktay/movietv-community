namespace MovieTV.Web.Services.AI;

/// <summary>The request was invalid (blank prompt, too many titles, ...). The message is safe to show to the user.</summary>
public class AiRequestException : Exception
{
    public AiRequestException(string message) : base(message) { }
}

/// <summary>
/// A provider returned something that cannot be repaired (no response, missing lists, comparison columns for the wrong titles...).
/// Unlike a bad individual recommendation, which the guard simply removes, this means the provider is faulty. It is a server-side
/// problem, so the message is generic and callers should answer with an error status rather than show provider output.
/// </summary>
public class AiInvalidResponseException : Exception
{
    public AiInvalidResponseException(string message) : base(message) { }
}

/// <summary>
/// Raised by a real provider adapter when its service cannot be reached or refuses the call. The mock never raises it; it exists
/// so a future adapter reports failures the same way <c>TmdbUnavailableException</c> does for the catalog.
/// </summary>
public class AiProviderUnavailableException : Exception
{
    public AiProviderUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}
