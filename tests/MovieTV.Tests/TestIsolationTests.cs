using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MovieTV.Tests;

/// <summary>
/// Guard for the whole test project: EVERY web-app factory in these tests (including any added later) must run on a temporary
/// SQLite file and a temporary Data Protection key ring, never the developer's real database or key ring.
/// </summary>
public class TestIsolationTests
{
    private static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

    private static bool Under(string path, string folder) => Full(path).StartsWith(Full(folder), StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<object[]> Factories() =>
        typeof(TestIsolationTests).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(WebApplicationFactory<Program>).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.Name)
            .Select(t => new object[] { t });

    [Fact]
    public void Every_factory_with_a_default_constructor_is_covered_by_this_guard()
    {
        // If a factory needs constructor arguments it would silently escape the theory below; make that visible.
        var uncovered = typeof(TestIsolationTests).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(WebApplicationFactory<Program>).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is null)
            .Select(t => t.Name).ToList();
        Assert.Empty(uncovered);
        Assert.True(Factories().Count() >= 8);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public void Each_factory_uses_a_temporary_database_and_a_temporary_key_ring(Type factoryType)
    {
        var temp = Path.GetTempPath();
        var realKeyRing = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ASP.NET");
        using var factory = (WebApplicationFactory<Program>)Activator.CreateInstance(factoryType)!;

        var services = factory.Services;   // builds the host exactly as a test would

        var repo = services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository;
        var dir = Assert.IsType<FileSystemXmlRepository>(repo).Directory.FullName;
        Assert.True(Under(dir, temp), $"{factoryType.Name}: key ring {dir} is not under the temp folder");
        Assert.False(Under(dir, realKeyRing), $"{factoryType.Name}: key ring {dir} is the developer's real location");

        var connection = services.GetRequiredService<IConfiguration>().GetConnectionString("Default");
        var dataSource = new SqliteConnectionStringBuilder(connection).DataSource;
        Assert.True(Under(Path.GetDirectoryName(Path.GetFullPath(dataSource))!, temp), $"{factoryType.Name}: database {dataSource} is not under the temp folder");
        Assert.DoesNotContain("App_Data", dataSource);
    }
}
