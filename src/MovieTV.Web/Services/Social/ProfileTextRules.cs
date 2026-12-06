using System.ComponentModel.DataAnnotations;

namespace MovieTV.Web.Services.Social;

/// <summary>
/// Content rules for the free text a member chooses to show other people (display name, bio). Output is always HTML-encoded, so these
/// rules are about spoofing, not injection:
/// <list type="bullet">
/// <item>No control characters (a bio may contain line breaks and tabs) and no invisible or direction-changing characters
/// (zero-width space, left-to-right / right-to-left marks and overrides, isolates, BOM), which can make text read differently from what it is.</item>
/// <item>A display name may not imitate the label the site itself uses (<c>Sample / Fictional</c>) or contain a staff title
/// (<c>Admin</c>, <c>Moderator</c>, ...), however it is spaced or punctuated, so a real member cannot pose as a fictional demo member or as staff.
/// The word "sample" by itself inside an ordinary name is allowed.</item>
/// </list>
/// Normal names in any script, accents, hyphens, apostrophes and emoji (zero-width joiners are allowed) are accepted.
/// </summary>
public static class ProfileTextRules
{
    private static readonly HashSet<int> Invisible = new()
    {
        0x061C, 0x200B, 0x200E, 0x200F, 0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2060, 0x2066, 0x2067, 0x2068, 0x2069, 0xFEFF,
    };

    /// <summary>Staff titles: a display name may not contain one as a word (so "Site Admin" and "A.d.m.i.n" are refused).</summary>
    private static readonly HashSet<string> StaffTitles = new(StringComparer.Ordinal)
        { "admin", "administrator", "moderator", "system", "support", "staff", "official" };

    /// <summary>Words that, next to "sample", make a name read like the site's own "Sample / Fictional" label.</summary>
    private static readonly HashSet<string> SampleLabelCompanions = new(StringComparer.Ordinal)
        { "fictional", "demo", "member", "account", "user" };

    public const string BadCharacters = "can't contain control characters or invisible direction characters.";
    public const string Imitation = "That display name isn't allowed: names can't imitate the Sample / Fictional labels or staff titles such as Admin or Moderator.";

    /// <summary>Null when the (already trimmed) display name is acceptable, otherwise a message that is safe to show.</summary>
    public static string? CheckDisplayName(string? name)
    {
        name ??= string.Empty;
        if (HasBadCharacters(name, allowLineBreaks: false)) return "A display name " + BadCharacters;
        if (Imitates(name)) return Imitation;
        return null;
    }

    /// <summary>Null when the (already trimmed) bio is acceptable. Line breaks and tabs are allowed.</summary>
    public static string? CheckBio(string? bio) =>
        HasBadCharacters(bio ?? string.Empty, allowLineBreaks: true) ? "A bio " + BadCharacters : null;

    /// <summary>Null when the (already trimmed) message body has no bad characters. Line breaks and tabs are allowed. Length and blank checks are the caller's job.</summary>
    public static string? CheckMessage(string? body) =>
        HasBadCharacters(body ?? string.Empty, allowLineBreaks: true) ? "A message " + BadCharacters : null;

    private static bool HasBadCharacters(string s, bool allowLineBreaks)
    {
        foreach (var ch in s)
        {
            if (Invisible.Contains(ch)) return true;
            if (char.IsControl(ch) && !(allowLineBreaks && (ch is '\n' or '\r' or '\t'))) return true;
        }
        return false;
    }

    private static bool Imitates(string name)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch)) current.Append(char.ToLowerInvariant(ch));
            else if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
        }
        if (current.Length > 0) words.Add(current.ToString());

        if (words.Any(StaffTitles.Contains)) return true;
        var squashed = string.Concat(words);   // catches "A d m i n" and "A.d.m.i.n"
        if (StaffTitles.Contains(squashed) || squashed is "sample" or "fictional") return true;
        if (squashed.Contains("fictional", StringComparison.Ordinal)) return true;

        // "sample" alone, or next to a label word ("Sample Member", "Sample Demo Account"), imitates the site's label. The word inside an
        // otherwise ordinary name ("Sample Okafor", "Test pp_sample_viewer") does not.
        return words.Contains("sample") && (words.Count == 1 || words.Any(SampleLabelCompanions.Contains));
    }
}

/// <summary>Applies <see cref="ProfileTextRules.CheckDisplayName"/> to a model property (used by registration so it cannot bypass the settings rules).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class DisplayNameRulesAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        var problem = ProfileTextRules.CheckDisplayName((value as string)?.Trim());
        return problem is null ? ValidationResult.Success : new ValidationResult(problem);
    }
}
