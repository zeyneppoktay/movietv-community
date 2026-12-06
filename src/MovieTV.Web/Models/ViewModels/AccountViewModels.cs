using System.ComponentModel.DataAnnotations;
using MovieTV.Web.Services.Social;

namespace MovieTV.Web.Models.ViewModels;

public class LoginViewModel
{
    [Required(ErrorMessage = AuthMessages.LoginUserRequired), StringLength(40)]
    public string Username { get; set; } = string.Empty;

    [Required(ErrorMessage = AuthMessages.LoginPasswordRequired), StringLength(64), DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    public string? ReturnUrl { get; set; }
    public bool DemoEnabled { get; set; }
}

/// <summary>
/// The ONE set of validation messages for the log-in and registration forms. The model attributes, the controller and the
/// browser script (the register page loads this set from /js/auth-messages.js) all use these exact texts.
/// </summary>
public static class AuthMessages
{
    public const string LoginUserRequired = "Enter your username.";
    public const string LoginPasswordRequired = "Enter your password.";

    public const string NameRequired = "Enter your name (at least 2 characters).";
    public const string NameLength = "Enter a name between 2 and 40 characters.";
    public const string UserRequired = "Choose a username.";
    public const string UserFormat = "Use 3-20 letters, numbers or underscores.";
    public const string UserTaken = "That username is already taken. Try another.";
    public const string EmailRequired = "Enter your e-mail address.";
    public const string EmailInvalid = "Enter a valid e-mail address, like name@example.com.";
    /// <summary>Shown when the e-mail address cannot be used. It deliberately does not say that an account has that address.</summary>
    public const string RegistrationRefused = "We couldn't create an account with these details. If you already have an account, log in instead.";
    public const string LoginFailed = "Incorrect username or password. Check your details, or register a new account.";
    public const string PasswordRequired = "Choose a password.";
    public const string PasswordShort = "Use at least 8 characters.";
    public const string PasswordMix = "Include at least one letter and one number.";
    public const string ConfirmRequired = "Repeat your password.";
    public const string ConfirmMismatch = "The passwords do not match.";
    public const string TermsRequired = "Please accept the terms to continue.";

    /// <summary>The set handed to the browser script, keyed by short names.</summary>
    public static readonly IReadOnlyDictionary<string, string> ForScript = new Dictionary<string, string>
    {
        ["nameRequired"] = NameRequired, ["nameLength"] = NameLength,
        ["userRequired"] = UserRequired, ["userFormat"] = UserFormat, ["userTaken"] = UserTaken,
        ["emailRequired"] = EmailRequired, ["emailInvalid"] = EmailInvalid,
        ["passwordRequired"] = PasswordRequired, ["passwordShort"] = PasswordShort, ["passwordMix"] = PasswordMix,
        ["confirmRequired"] = ConfirmRequired, ["confirmMismatch"] = ConfirmMismatch,
        ["termsRequired"] = TermsRequired,
    };
}

/// <summary>A password needs at least one letter and one number (the rule shown in the hint; the length is checked separately).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class PasswordLetterAndNumberAttribute : ValidationAttribute
{
    public PasswordLetterAndNumberAttribute() : base(AuthMessages.PasswordMix) { }

    // A missing or empty value is the [Required] attribute's business.
    public override bool IsValid(object? value) =>
        value is not string s || s.Length == 0 || (s.Any(char.IsLetter) && s.Any(char.IsDigit));
}

public class RegisterViewModel
{
    [Required(ErrorMessage = AuthMessages.NameRequired), StringLength(40, MinimumLength = 2, ErrorMessage = AuthMessages.NameLength), DisplayNameRules]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = AuthMessages.UserRequired), RegularExpression("^[A-Za-z0-9_]{3,20}$", ErrorMessage = AuthMessages.UserFormat)]
    public string Username { get; set; } = string.Empty;

    [Required(ErrorMessage = AuthMessages.EmailRequired), EmailAddress(ErrorMessage = AuthMessages.EmailInvalid), StringLength(80)]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = AuthMessages.PasswordRequired), StringLength(64, MinimumLength = 8, ErrorMessage = AuthMessages.PasswordShort), PasswordLetterAndNumber, DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = AuthMessages.ConfirmRequired), Compare(nameof(Password), ErrorMessage = AuthMessages.ConfirmMismatch), DataType(DataType.Password)]
    public string Confirm { get; set; } = string.Empty;

    [Range(typeof(bool), "true", "true", ErrorMessage = AuthMessages.TermsRequired)]
    public bool Terms { get; set; }

    public string? ReturnUrl { get; set; }
}
