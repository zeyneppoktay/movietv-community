using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MovieTV.Web.Data.Entities;
using MovieTV.Web.Options;
using MovieTV.Web.Services.Accounts;

namespace MovieTV.Web.Data;

public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";
}

/// <summary>Applies migrations and seeds roles and (in demo mode only) the demo accounts. Idempotent.</summary>
public class DatabaseSeeder
{
    private readonly AppDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly RoleManager<IdentityRole> _roles;
    private readonly IUserProvisioningService _provisioning;
    private readonly DemoOptions _demo;
    private readonly ILogger<DatabaseSeeder> _log;
    private readonly SampleCommunitySeeder _sampleCommunity;

    public DatabaseSeeder(AppDbContext db, UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles,
        IUserProvisioningService provisioning, IOptions<DemoOptions> demo, ILogger<DatabaseSeeder> log, SampleCommunitySeeder sampleCommunity)
    {
        _db = db; _users = users; _roles = roles; _provisioning = provisioning; _demo = demo.Value; _log = log; _sampleCommunity = sampleCommunity;
    }

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await _db.Database.MigrateAsync(ct);

        foreach (var role in new[] { Roles.Admin, Roles.User })
            if (!await _roles.RoleExistsAsync(role))
                await _roles.CreateAsync(new IdentityRole(role));

        if (!_demo.Enabled) return;

        await EnsureDemoUserAsync(DemoOptions.UserName, "Mia Alvarez", "mia@demo.invalid", _demo.UserPassword, Roles.User);
        await EnsureDemoUserAsync(DemoOptions.AdminName, "Alex Moreno", "alex@demo.invalid", _demo.AdminPassword, Roles.Admin);

        // Fictional sample community (members, ratings, reviews), only ever created in demo mode and always labelled Sample.
        await _sampleCommunity.SeedAsync(ct);

    }


    private async Task EnsureDemoUserAsync(string userName, string display, string email, string? password, string role)
    {
        var user = await _users.FindByNameAsync(userName);
        if (user is null)
        {
            if (string.IsNullOrWhiteSpace(password))
            {
                _log.LogWarning("Demo account {User} not created: no Demo password configured.", userName);
                return;
            }
            user = new ApplicationUser { UserName = userName, Email = email, EmailConfirmed = true, DisplayName = display, IsSample = false };
            var result = await _users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                _log.LogError("Could not create demo account {User}: {Errors}", userName, string.Join("; ", result.Errors.Select(e => e.Description)));
                return;
            }
        }
        if (!await _users.IsInRoleAsync(user, role)) await _users.AddToRoleAsync(user, role);
        await _provisioning.ProvisionAsync(user.Id);
    }
}
