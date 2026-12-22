using CryptoBook.Services;

using System.IO;
using System.Text;

using Xunit;

namespace CryptoBook.Tests;

public sealed class AdbAndroidStorageBridgeTests
{
    [Fact]
    public async Task GetChildren_ThousandFiles_UsesOneAdbShellWithBatchedStat()
    {
        var output = new StringBuilder();
        for(int i = 0; i < 1000; i++)
            output.Append($"/dir's/file{i}\0");
        output.Append('\0');
        for(int i = 0; i < 1000; i++)
            output.Append($"regular file|{i}|0\n");
        output.Append('\0');

        int calls = 0;
        var bridge = new AdbAndroidStorageBridge("adb.exe", (start, _) =>
        {
            calls++;
            Assert.Equal(["-s", "phone", "shell"], start.ArgumentList.Take(3));
            Assert.Equal(4, start.ArgumentList.Count);
            string script = start.ArgumentList[3];
            Assert.Contains(@"find '/dir'\''s'", script);
            Assert.Contains("stat -c", script);
            Assert.EndsWith("{} +", script);
            return Task.FromResult(new AdbAndroidStorageBridge.ProcessResult(0, output.ToString(), ""));
        });

        var entries = await bridge.GetChildrenAsync("phone", "/dir's");

        Assert.Equal(1, calls);
        Assert.Equal(1000, entries.Count);
        Assert.Equal(499500, entries.Sum(entry => entry.Size));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetChildren_PartialFailure_RetriesWholeDirectoryOnlyOnce(bool recovered)
    {
        int calls = 0;
        var bridge = new AdbAndroidStorageBridge("adb.exe", (_, _) =>
        {
            calls++;
            return Task.FromResult(calls == 2 && recovered
                ? new AdbAndroidStorageBridge.ProcessResult(0, "/d/b\0\0regular file|2|0\n\0", "")
                : new AdbAndroidStorageBridge.ProcessResult(1, "/d/a\0/d/b\0\0regular file|2|0\n", ""));
        });

        if(recovered)
        {
            var entry = Assert.Single(await bridge.GetChildrenAsync("phone", "/d"));
            Assert.Equal("b", entry.Name);
            Assert.Equal(2, entry.Size);
        }
        else
        {
            var error = await Assert.ThrowsAsync<IOException>(() => bridge.GetChildrenAsync("phone", "/d"));
            Assert.DoesNotContain("/d/a", error.Message);
        }
        Assert.Equal(2, calls);
    }

    [Fact]
    public void ParseChildren_MatchesNamesAndMetadataAcrossBatches()
    {
        const string name = "  O'Brien | $x\nфайл  ";
        const string output = "/dir/" + name + "\0/dir/.hidden\0\0" +
            "regular file|5000000000|1\ndirectory|4096|2\n\0" +
            "/dir/link\0\0symbolic link|12|3\n\0";

        var entries = AdbAndroidStorageBridge.ParseChildren(output, CancellationToken.None);

        Assert.Equal(3, entries.Count);
        Assert.Equal(name, entries[0].Name);
        Assert.Equal("/dir/" + name, entries[0].Path);
        Assert.Equal(5_000_000_000, entries[0].Size);
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(1), entries[0].LastWriteTimeUtc);
        Assert.True(entries[1].IsContainer);
        Assert.True(entries[1].IsHidden);
        Assert.Equal(0, entries[1].Size);
        Assert.Equal("link", entries[2].Name);
        Assert.False(entries[2].IsContainer);
        Assert.Equal(12, entries[2].Size);
    }

    [Fact]
    public void ParseChildren_EmptyDirectoryIsValid()
    {
        Assert.Empty(AdbAndroidStorageBridge.ParseChildren("", CancellationToken.None));
    }

    [Theory]
    [InlineData("/dir/name\0")]
    [InlineData("/dir/name\0\0regular file|1|1\n")]
    [InlineData("/dir/name\0/dir/other\0\0regular file|1|1\n\0")]
    [InlineData("/dir/name\0\0regular file|1|1\nregular file|2|2\n\0")]
    [InlineData("/dir/name\0\0regular file|bad|1\n\0")]
    [InlineData("/dir/name\0\0regular file|1|1\n\0truncated")]
    public void ParseChildren_RejectsIncompleteOrMismatchedData(string output)
    {
        Assert.Throws<IOException>(() =>
            AdbAndroidStorageBridge.ParseChildren(output, CancellationToken.None));
    }
}
