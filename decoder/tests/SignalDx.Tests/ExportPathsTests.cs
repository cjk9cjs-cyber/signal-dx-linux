using SignalDx.Logging;
using Xunit;

namespace SignalDx.Tests;

public class ExportPathsTests
{
    [Fact]
    public void Ensure_CreatesConfiguredFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "signal-dx-export-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string resolved = ExportPaths.Ensure("  " + dir + "  ");

            Assert.Equal(dir, resolved);
            Assert.True(Directory.Exists(dir));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Effective_UsesDefaultFolderWhenBlank()
    {
        Assert.Equal(ExportPaths.DefaultFolder, ExportPaths.Effective("   "));
        Assert.Equal(ExportPaths.DefaultFolder, ExportPaths.Effective(null));
    }
}
