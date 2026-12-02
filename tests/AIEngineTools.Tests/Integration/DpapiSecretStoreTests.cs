using System.Security.Cryptography;
using System.Text;
using AIEngineTools.Infrastructure;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Integration;

public sealed class DpapiSecretStoreTests
{
    [Fact]
    public void Secret_round_trips_and_never_lands_on_disk_in_clear()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var temp = new TempDir("aiet-dpapi");
        var store = new DpapiSecretStore(temp.Path);
        const string value = "fictional-test-value-0123456789";
        store.Save("mcp:github", value);

        Assert.True(store.Exists("mcp:github"));
        Assert.Equal(value, store.Load("mcp:github"));
        var file = Assert.Single(Directory.GetFiles(temp.Path));
        var bytes = File.ReadAllBytes(file);
        Assert.DoesNotContain("github", Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)));
        Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(value)));
        Assert.ThrowsAny<CryptographicException>(() => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));

        Assert.Null(store.Load("mcp:sentry"));
        store.Delete("mcp:github");
        Assert.False(store.Exists("mcp:github"));
        Assert.Null(store.Load("mcp:github"));
    }
}
