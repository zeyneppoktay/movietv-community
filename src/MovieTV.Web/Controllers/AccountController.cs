using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Models.ViewModels;
using MovieTV.Web.Options;
using MovieTV.Web.Security;
using MovieTV.Web.Services.Accounts;

namespace MovieTV.Web.Controllers;

public class AccountController : Controller
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly SignInManager<ApplicationUser> _signIn;
    private readonly IUserProvisioningService _provisioning;
    private readonly DemoOptions _demo;
    private readonly ILogger<AccountController> _log;
    private readonly AuthThrottle _throttle;
    private readonly AuthLimitOptions _limits;
    private readonly IWebHostEnvironment _env;
    private static string? _decoyHash;

    public AccountController(UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn,
        IUserProvisioningService provisioning, IOptions<DemoOptions> demo, ILogger<AccountController> log,
        AuthThrottle throttle, IOptions<AuthLimitOptions> limits, IWebHostEnvironment env)
    {
        _users = users; _signIn = signIn; _provisioning = provisioning; _demo = demo.Value; _log = log;
        _throttle = throttle; _limits = limits.Value; _env = env;
    }

    private string Client => AuthThrottle.ClientKey(HttpContext.Connection.RemoteIpAddress);

    // ---------------------------------------------------------------- login
    [HttpGet, AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        ViewData["Title"] = "Log in";
        return View(new LoginViewModel { ReturnUrl = returnUrl, DemoEnabled = _demo.Enabled });
    }

    [HttpPost, AllowAnonymous]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        ViewData["Title"] = "Log in";
        model.DemoEnabled = _demo.Enabled;
        if (!_throttle.TryTake("login|" + Client, Limit.Of(_limits.LoginAttemptsPerAddress, _limits.LoginAddressWindowSeconds), out var wait))
            return LoginThrottled(model, wait);
        if (!ModelState.IsValid) return View(model);

        var userName = model.Username.Trim().ToLowerInvariant();
        // Counted for whatever name was typed, whether or not it exists, so being throttled says nothing about the account.
        var pair = "login-pair|" + Client + "|" + userName;
        var account = "login-account|" + userName;
        if (!_throttle.TryTake(pair, Limit.Of(_limits.LoginFailuresPerAccountAndAddress, _limits.LoginFailureWindowSeconds), out wait) ||
            !_throttle.TryTake(account, Limit.Of(_limits.LoginFailuresPerAccount, _limits.LoginAccountWindowSeconds), out wait))
            return LoginThrottled(model, wait);

        var user = await _users.FindByNameAsync(userName);
        if (user is not null && !user.IsSample && !DemoAccountPolicy.IsBlocked(_env, userName))
        {
            var result = await _signIn.PasswordSignInAsync(user, model.Password, isPersistent: true, lockoutOnFailure: false);
            if (result.Succeeded)
            {
                _throttle.Reset(pair);
                _throttle.Refund(account);
                return LocalRedirect(SafeReturnUrl(model.ReturnUrl));
            }
        }
        else SpendPasswordCheckTime(model.Password);
        _log.LogInformation("Failed login attempt.");   // never what was typed: people sometimes type a password into the username box
        model.Password = string.Empty;
        // One generic message: do not reveal whether the username exists.
        ModelState.AddModelError(string.Empty, AuthMessages.LoginFailed);
        return View(model);
    }

    /// <summary>Does the same hashing work as a real password check, so response time does not show whether a username exists.</summary>
    private void SpendPasswordCheckTime(string password)
    {
        var decoy = new ApplicationUser();
        _decoyHash ??= _users.PasswordHasher.HashPassword(decoy, "decoy-password-1");
        _users.PasswordHasher.VerifyHashedPassword(decoy, _decoyHash, password);
    }

    private IActionResult LoginThrottled(LoginViewModel model, TimeSpan wait)
    {
        model.Password = string.Empty;
        ModelState.Remove(nameof(model.Password));
        ModelState.AddModelError(string.Empty, Throttled(wait));
        return View("Login", model);
    }

    /// <summary>Marks the response as 429 with Retry-After and returns the message to show.</summary>
    private string Throttled(TimeSpan wait)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        Response.StatusCode = StatusCodes.Status429TooManyRequests;
        Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var minutes = (seconds + 59) / 60;
        return $"Too many attempts. Please wait about {minutes} minute{(minutes == 1 ? "" : "s")} and try again.";
    }

    // ---------------------------------------------------------------- demo shortcuts (Development / Demo mode only)
    [HttpPost, AllowAnonymous]
    public async Task<IActionResult> DemoLogin(string role, string? returnUrl = null)
    {
        // Only the ordinary demo member has a password-less shortcut. The administrator always logs in with a password.
        if (!_demo.Enabled || !HttpHardening.IsLocalOnly(_env) || string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase)) return NotFound();
        var user = await _users.FindByNameAsync(DemoOptions.UserName);
        if (user is null || await _users.IsInRoleAsync(user, Roles.Admin)) return NotFound();
        await _signIn.SignInAsync(user, isPersistent: false);
        return LocalRedirect(SafeReturnUrl(returnUrl));
    }

    // ---------------------------------------------------------------- register
    [HttpGet, AllowAnonymous]
    public IActionResult Register(string? returnUrl = null)
    {
        ViewData["Title"] = "Create an account";
        return View(new RegisterViewModel { ReturnUrl = returnUrl });
    }

    [HttpPost, AllowAnonymous]
    public async Task<IActionResult> Register(RegisterViewModel model)
    {
        ViewData["Title"] = "Create an account";
        if (!_throttle.TryTake("register|" + Client, Limit.Of(_limits.RegisterAttemptsPerAddress, _limits.RegisterWindowSeconds), out var wait))
            return RegisterThrottled(model, wait);
        if (!ModelState.IsValid) return Clean(model);

        var userName = model.Username.Trim().ToLowerInvariant();
        if (DemoAccountPolicy.IsBlocked(_env, userName))
        {
            ModelState.AddModelError(nameof(model.Username), AuthMessages.UserTaken);
            return Clean(model);
        }
        var created = "register-created|" + Client;
        if (!_throttle.TryTake(created, Limit.Of(_limits.AccountsPerAddress, _limits.AccountsWindowSeconds), out wait))
            return RegisterThrottled(model, wait);
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = model.Email.Trim(),
            DisplayName = model.Name.Trim(),
            EmailConfirmed = false,
        };
        var result = await _users.CreateAsync(user, model.Password);
        if (!result.Succeeded)
        {
            _throttle.Refund(created);
            foreach (var e in result.Errors)
            {
                var key = e.Code switch
                {
                    "DuplicateUserName" or "InvalidUserName" => nameof(model.Username),
                    "InvalidEmail" => nameof(model.Email),
                    var c when c.StartsWith("Password", StringComparison.Ordinal) => nameof(model.Password),
                    _ => string.Empty,
                };
                // Identity's own wording is replaced by the shared message set, so the page never shows two phrasings of one rule.
                var msg = e.Code switch
                {
                    "DuplicateUserName" => AuthMessages.UserTaken,
                    "InvalidUserName" => AuthMessages.UserFormat,
                    "DuplicateEmail" => AuthMessages.RegistrationRefused,   // form level: e-mail addresses are private
                    "InvalidEmail" => AuthMessages.EmailInvalid,
                    "PasswordTooShort" => AuthMessages.PasswordShort,
                    "PasswordRequiresDigit" => AuthMessages.PasswordMix,
                    _ => e.Description,
                };
                ModelState.AddModelError(key, msg);
            }
            return Clean(model);
        }

        await _users.AddToRoleAsync(user, Roles.User);
        await _provisioning.ProvisionAsync(user.Id);
        await _signIn.SignInAsync(user, isPersistent: true);
        return LocalRedirect(SafeReturnUrl(model.ReturnUrl));
    }

    private IActionResult RegisterThrottled(RegisterViewModel model, TimeSpan wait)
    {
        ModelState.AddModelError(string.Empty, Throttled(wait));
        return Clean(model);
    }

    private IActionResult Clean(RegisterViewModel model)
    {
        // Never echo the passwords back (the inputs also render value=""), but KEEP their error messages so the page explains the problem.
        model.Password = string.Empty; model.Confirm = string.Empty;
        foreach (var key in new[] { nameof(model.Password), nameof(model.Confirm) })
            if (ModelState.TryGetValue(key, out var entry)) { entry.RawValue = string.Empty; entry.AttemptedValue = string.Empty; }
        return View("Register", model);
    }

    // ---------------------------------------------------------------- logout / denied / ajax check
    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await _signIn.SignOutAsync();
        return RedirectToAction("Index", "Home");
    }

    [HttpGet, AllowAnonymous]
    public IActionResult AccessDenied()
    {
        ViewData["Title"] = "Access denied";
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    /// <summary>AJAX helper for the registration form (JSON).</summary>
    [HttpGet, AllowAnonymous]
    public async Task<IActionResult> UsernameAvailable(string? u)
    {
        if (!_throttle.TryTake("username-check|" + Client, Limit.Of(_limits.UsernameChecksPerAddress, _limits.UsernameCheckWindowSeconds), out var wait))
            return new JsonResult(new { error = Throttled(wait) }) { StatusCode = StatusCodes.Status429TooManyRequests };
        var name = (u ?? string.Empty).Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9_]{3,20}$"))
            return Json(new { available = false, reason = "invalid" });
        return Json(new { available = !DemoAccountPolicy.IsBlocked(_env, name) && await _users.FindByNameAsync(name) is null });
    }

    /// <summary>
    /// The registration form's validation messages as a script (<c>window.MTC_AUTH_MESSAGES</c>), generated from <see cref="AuthMessages"/>
    /// so the server, the page and the browser script always use the same texts. It is served by the application, so there is no static copy
    /// to drift, and the message text is not repeated inside the page's markup.
    /// </summary>
    [HttpGet("/js/auth-messages.js"), AllowAnonymous, ResponseCache(Duration = 300, Location = ResponseCacheLocation.Any)]
    public ContentResult AuthMessagesScript() =>
        Content("window.MTC_AUTH_MESSAGES = " + System.Text.Json.JsonSerializer.Serialize(AuthMessages.ForScript) + ";", "application/javascript; charset=utf-8");

    private string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action("Index", "Home")!;
}
