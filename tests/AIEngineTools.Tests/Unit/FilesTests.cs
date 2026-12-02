using AIEngineTools.Application;
using AIEngineTools.Tests.Support;

namespace AIEngineTools.Tests.Unit;

public sealed class FilesTests
{
    [Fact]
    public async Task Atomic_write_waits_for_a_reader_that_briefly_holds_the_file()
    {
        using var temp = new TempDir();
        var path = temp.File("CLAUDE.md", "old");
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(300).ContinueWith(_ => reader.Dispose(), TaskScheduler.Default);

        Files.WriteAtomic(path, "new");
        await release;

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public void Atomic_write_that_cannot_replace_the_file_leaves_no_temp_behind()
    {
        using var temp = new TempDir();
        var path = temp.File("CLAUDE.md", "old");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Contains("in use", Assert.Throws<IOException>(() => Files.WriteAtomic(path, "new")).Message, StringComparison.Ordinal);
        }

        Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }
}
