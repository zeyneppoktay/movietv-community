#:sdk Microsoft.NET.Sdk.Web
// Safety probe used by run-smoke.ps1 BEFORE the application is started.
// It builds configuration the way the real app does (the project's own appsettings files + environment variables + command-line
// arguments) and prints which SQLite file the app WOULD use. It opens no database and creates no file.
//   dotnet run config-probe.cs -- <web project folder> [--ConnectionStrings:Default=Data Source=<path>]
if (args.Length == 0) { Console.Error.WriteLine("usage: config-probe.cs <web project folder> [configuration arguments]"); return 2; }

var contentRoot = Path.GetFullPath(args[0]);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args[1..], ContentRootPath = contentRoot });
var connection = builder.Configuration.GetConnectionString("Default") ?? "Data Source=App_Data/movietv.db";   // the app's own fallback
const string prefix = "Data Source=";
if (!connection.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine("unexpected connection string shape"); return 3; }

Console.WriteLine("ENVIRONMENT=" + builder.Environment.EnvironmentName);
Console.WriteLine("EFFECTIVE=" + connection);
Console.WriteLine("FULLPATH=" + Path.GetFullPath(connection[prefix.Length..], contentRoot));
return 0;
