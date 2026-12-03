using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using OfficeBooking.Web;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Server settings file outside the app folder (T08b, ADR-028).</summary>
[Trait("Category", "Unit")]
public sealed class ServerSettingsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ob-settings-").FullName;

    [Fact]
    public void File_OverridesAppSettings_ButEnvironmentVariablesStillWin()
    {
        var path = WriteSettings("""{ "ObServerSettingsTest": { "A": "file", "B": "file" } }""");
        var builder = new ConfigurationBuilder()
            .AddEnvironmentVariables("DOTNET_")
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ObServerSettingsTest:A"] = "appsettings", ["ObServerSettingsTest:B"] = "appsettings" })
            .AddEnvironmentVariables();
        builder.AddInMemoryCollection(new Dictionary<string, string?> { ["ObServerSettingsTest:B"] = "later-source" });

        builder.AddServerSettingsFile(path);
        var configuration = builder.Build();

        Assert.Equal("file", configuration["ObServerSettingsTest:A"]);
        Assert.Equal("later-source", configuration["ObServerSettingsTest:B"]);
        var sources = builder.Sources.ToList();
        // Inserted before the last unprefixed environment source (index 2): the status file default, then the file.
        Assert.Equal(3, sources.FindIndex(s => s is Microsoft.Extensions.Configuration.Json.JsonConfigurationSource));
    }

    [Fact]
    public void WebApplicationBuilder_FileOverridesAppSettingsJson()
    {
        // Regression: the builder has a DOTNET_-prefixed environment source before appsettings.json.
        var path = WriteSettings("""{ "Serilog": { "WriteTo": { "File": { "Args": { "path": "C:\\logs\\server-.log" } } } } }""");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = Path.GetDirectoryName(typeof(ServerSettings).Assembly.Location),
            EnvironmentName = "Production",
        });

        builder.Configuration.AddServerSettingsFile(path);

        Assert.Equal("C:\\logs\\server-.log", builder.Configuration["Serilog:WriteTo:File:Args:path"]);
        Assert.Equal("File", builder.Configuration["Serilog:WriteTo:File:Name"]);
    }

    [Fact]
    public void DemoLoginFile_NextToSettingsFile_IsOptionalAndOverridesIt()
    {
        var path = WriteSettings("""{ "DemoLogin": { "Enabled": false, "ExpiresAt": "2026-01-01T00:00:00Z" } }""");
        var builder = new ConfigurationBuilder().AddEnvironmentVariables();

        builder.AddServerSettingsFile(path);
        Assert.Equal("False", builder.Build()["DemoLogin:Enabled"], ignoreCase: true);

        File.WriteAllText(Path.Combine(_directory, ServerSettings.DemoLoginFileName), """{ "DemoLogin": { "Enabled": true } }""");
        var withDemo = new ConfigurationBuilder().AddEnvironmentVariables();
        withDemo.AddServerSettingsFile(path);
        var configuration = withDemo.Build();

        Assert.Equal("True", configuration["DemoLogin:Enabled"], ignoreCase: true);
        Assert.Equal("2026-01-01T00:00:00Z", configuration["DemoLogin:ExpiresAt"]);
    }

    [Fact]
    public void EmailFile_NextToSettingsFile_IsOptional_AndEnvironmentVariablesStillWin()
    {
        var path = WriteSettings("""{ "ConnectionStrings": { "OfficeBooking": "Host=db" } }""");
        var without = new ConfigurationBuilder().AddEnvironmentVariables();
        without.AddServerSettingsFile(path);
        Assert.Null(without.Build()["Smtp:Host"]);

        File.WriteAllText(Path.Combine(_directory, ServerSettings.EmailFileName),
            """{ "ReportMail": { "Enabled": true }, "Smtp": { "Host": "smtp.company.example", "Password": "from-file" } }""");
        var builder = new ConfigurationBuilder().AddEnvironmentVariables();
        builder.AddInMemoryCollection(new Dictionary<string, string?> { ["Smtp:Password"] = "from-environment" });
        builder.AddServerSettingsFile(path);
        var configuration = builder.Build();

        Assert.Equal("smtp.company.example", configuration["Smtp:Host"]);
        Assert.Equal("True", configuration["ReportMail:Enabled"], ignoreCase: true);
        Assert.Equal("from-environment", configuration["Smtp:Password"]); // later sources (environment) override the file
        Assert.Equal("Host=db", configuration["ConnectionStrings:OfficeBooking"]);
    }

    [Fact]
    public void UpdateStatusFile_DefaultsToTheSettingsFolder_AndTheSettingsFileCanOverrideIt()
    {
        var path = WriteSettings("""{ "ConnectionStrings": { "OfficeBooking": "Host=db" } }""");
        var builder = new ConfigurationBuilder().AddEnvironmentVariables();
        builder.AddServerSettingsFile(path);
        Assert.Equal(Path.Combine(_directory, ServerSettings.UpdateStatusFileName), builder.Build()[ServerSettings.UpdateStatusFileKey]);

        var overridden = WriteSettings("""{ "Updater": { "StatusFile": "D:\\status\\update-status.json" } }""");
        var other = new ConfigurationBuilder().AddEnvironmentVariables();
        other.AddServerSettingsFile(overridden);
        Assert.Equal(@"D:\status\update-status.json", other.Build()[ServerSettings.UpdateStatusFileKey]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoPath_AddsNothing(string? path)
    {
        var builder = new ConfigurationBuilder();

        builder.AddServerSettingsFile(path);

        Assert.Empty(builder.Sources);
    }

    [Fact]
    public void MissingFile_FailsAtStartup()
    {
        var builder = new ConfigurationBuilder().AddServerSettingsFile(Path.Combine(_directory, "missing.json"));

        Assert.Throws<FileNotFoundException>(() => builder.Build());
    }

    [Fact]
    public void RelativePath_IsRejected()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ConfigurationBuilder().AddServerSettingsFile("settings.json"));

        Assert.Contains(ServerSettings.FileVariable, ex.Message, StringComparison.Ordinal);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string WriteSettings(string json)
    {
        var path = Path.Combine(_directory, "appsettings.Server.json");
        File.WriteAllText(path, json);
        return path;
    }
}
