using System.Text;
using Microsoft.Extensions.Configuration;
using SGSFramework.Core.FileStorages;
using Xunit;

namespace SGSFramework.Core.Tests;

public sealed class LocalFileStorageHelperTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "sgs-local-storage-tests-" + Guid.NewGuid().ToString("N"));

    private LocalFileStorageHelper<DummyEntity> CreateHelper()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:LocalRoot"] = _tempRoot
            })
            .Build();
        return new LocalFileStorageHelper<DummyEntity>(config);
    }

    [Fact]
    public async Task SaveAndResolve_ValidRelativePath_SucceedsWithinRoot()
    {
        var helper = CreateHelper();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("ok"));

        var link = await helper.SaveAsync(stream, "report.pdf", "signed/2026");
        var physical = helper.GetPhysicalPath(link);

        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_tempRoot)) + Path.DirectorySeparatorChar;
        Assert.StartsWith(normalizedRoot, physical, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(physical));
    }

    [Theory]
    [InlineData("../../Windows/System32/drivers/etc/hosts")]
    [InlineData("/../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("folder/file:ads.txt")]
    public void GetPhysicalPath_TraversalOrRootedInput_ThrowsUnauthorizedAccessException(string maliciousLink)
    {
        var helper = CreateHelper();
        Assert.Throws<UnauthorizedAccessException>(() => helper.GetPhysicalPath(maliciousLink));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/../../escape")]
    [InlineData("C:\\temp")]
    [InlineData("sub:stream")]
    public async Task SaveAsync_TraversalSubFolder_ThrowsUnauthorizedAccessException(string subFolder)
    {
        var helper = CreateHelper();
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("data"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => helper.SaveAsync(stream, "a.txt", subFolder));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class DummyEntity;
}
