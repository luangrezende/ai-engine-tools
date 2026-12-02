using AIEngineTools.Application.Registry;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class RegistrySchemaTests
{
    private static readonly string Schema = Path.Combine(TestHub.RealRepository, "registry", "schema.json");

    private const string Valid = """
        {"version":1,"projects":[{"id":"api","name":"api","path":"${PROJECTS_ROOT}/api","enabled":true,"confidentiality":"personal",
          "profiles":["dotnet"],"sync":{"enabled":true,"channel":"stable","auto":true},
          "audit":{"enabled":true,"autoFix":"off","timeoutMinutes":30},"settings":{"pendingFile":"docs/PENDING.md","mcp":["github"],"commands":{}}}]}
        """;

    [Fact]
    public void A_valid_entry_passes_the_schema()
    {
        using var temp = new TempDir();
        Assert.Empty(RegistrySchema.Validate(temp.File("projects.json", Valid), Schema));
    }

    [Fact]
    public void Display_name_follows_the_folder_even_when_the_stored_name_is_stale()
    {
        var entry = new ProjectEntry { Id = "shop-api", Name = "shop-api", Path = "${PROJECTS_ROOT}/shop-api-service" };
        Assert.Equal("shop-api-service", new RegisteredProject(entry, @"C:\repos\shop-api-service\", false, null).Name);
        Assert.Equal("shop-api", new RegisteredProject(entry, null, false, "root not defined").Name);
    }

    [Fact]
    public void Typo_wrong_enum_absolute_path_and_missing_field_are_reported()
    {
        using var temp = new TempDir();
        var broken = Valid
            .Replace("\"enabled\":true,\"confidentiality\"", "\"enabeld\":true,\"confidentiality\"", StringComparison.Ordinal)
            .Replace("\"channel\":\"stable\"", "\"channel\":\"beta\"", StringComparison.Ordinal)
            .Replace("${PROJECTS_ROOT}/api", "C:/repo/api", StringComparison.Ordinal)
            .Replace("\"timeoutMinutes\":30", "\"timeoutMinutes\":\"30\"", StringComparison.Ordinal);
        var issues = RegistrySchema.Validate(temp.File("projects.json", broken), Schema);
        Assert.Contains(issues, i => !i.IsError && i.Message.Contains("enabeld", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("missing required field: enabled", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("beta", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("C:/repo/api", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.IsError && i.Message.Contains("timeoutMinutes: expected type integer", StringComparison.Ordinal));
    }
}
