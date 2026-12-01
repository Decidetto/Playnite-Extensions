using KNARZhelper.FilesCommon;
using System;
using System.IO;
using System.Threading;
using Xunit;

namespace ScreenshotUtilities.Test;

public class FileHelperTest : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FileHelperTest", Guid.NewGuid().ToString("N"));

    public FileHelperTest() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private string TargetPath => Path.Combine(_folder, "group.json");

    private string[] TempFiles => Directory.GetFiles(_folder, "*.tmp");

    [Fact]
    public void AtomicWriteCreatesNewFile()
    {
        FileHelper.WriteAllBytesAtomic(TargetPath, [1, 2, 3], CancellationToken.None);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles);
    }

    [Fact]
    public void AtomicWriteReplacesExistingContent()
    {
        File.WriteAllBytes(TargetPath, [9, 9, 9, 9]);

        FileHelper.WriteAllBytesAtomic(TargetPath, [1, 2], CancellationToken.None);

        Assert.Equal([1, 2], File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles);
    }

    [Fact]
    public void AtomicWriteCreatesMissingFolder()
    {
        var path = Path.Combine(_folder, "sub", "group.json");

        FileHelper.WriteAllBytesAtomic(path, [1], CancellationToken.None);

        Assert.Equal([1], File.ReadAllBytes(path));
    }

    [Fact]
    public void CancellationBeforeCommitLeavesOldFileAndNoTempFile()
    {
        File.WriteAllBytes(TargetPath, [9]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => FileHelper.WriteAllBytesAtomic(TargetPath, [1, 2], cts.Token));

        Assert.Equal([9], File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles);
    }

    [Fact]
    public void FailedCommitLeavesOldFileAndNoTempFile()
    {
        File.WriteAllBytes(TargetPath, [9]);

        using (File.Open(TargetPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => FileHelper.WriteAllBytesAtomic(TargetPath, [1, 2], CancellationToken.None));
        }

        Assert.Equal([9], File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles);
    }
}
