using SystemGuardian.Core.Models;
using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;

/// <summary>
/// Duplicate detection must verify real content: same size (and even the same
/// partial hash) is not enough — only files sharing a full SHA-256 are
/// reported. Scans are read-only.
/// </summary>
public sealed class DuplicateFinderTests
{
    [Fact]
    public async Task Only_full_content_identical_files_are_reported()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sg-dupes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const int size = 200 * 1024; // larger than the 64 KiB partial window
            var a = Path.Combine(dir, "a.bin");
            var b = Path.Combine(dir, "b-identical.bin");
            var c = Path.Combine(dir, "c-same-partial-different-middle.bin");

            var data = new byte[size];            // all zeros
            await File.WriteAllBytesAsync(a, data);
            await File.WriteAllBytesAsync(b, data);
            var mutated = (byte[])data.Clone();
            mutated[size / 2] = 0xFF;             // differs only in the middle:
            await File.WriteAllBytesAsync(c, mutated); // first+last 64 KiB still match

            var result = await DuplicateFinder.FindAsync(dir);

            var group = Assert.Single(result.Groups);
            Assert.Equal(2, group.Paths.Count);
            Assert.Contains(group.Paths, p => p == a);
            Assert.Contains(group.Paths, p => p == b);
            Assert.DoesNotContain(group.Paths, p => p == c);
            Assert.Equal(size, group.FileSize);
            Assert.False(result.Truncated);
            // read-only: nothing was touched
            Assert.Equal(size, new FileInfo(a).Length);
            Assert.Equal(size, new FileInfo(c).Length);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* best effort */ }
        }
    }

    [Theory]
    [InlineData(0x1000)]
    [InlineData(0x400)]
    [InlineData(0x40000)]
    [InlineData(0x400000)]
    public void Offline_linked_and_recall_flags_are_excluded(int flag)
    {
        Assert.True(DuplicateFinder.IsExcludedAttribute((FileAttributes)flag));
        Assert.False(DuplicateFinder.IsExcludedAttribute(FileAttributes.Archive));
    }

    [Fact]
    public async Task Cloud_folder_and_nested_explicit_root_are_excluded()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sg-cloud-" + Guid.NewGuid().ToString("N"));
        var cloud = Path.Combine(dir, "CrossDevice", "Phone");
        Directory.CreateDirectory(cloud);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(cloud, "a.bin"), new byte[128]);
            await File.WriteAllBytesAsync(Path.Combine(cloud, "b.bin"), new byte[128]);
            var scan = await DuplicateFinder.FindAsync(dir);
            Assert.Empty(scan.Groups);
            Assert.Equal(0, scan.FilesScanned);
            var explicitRoot = await DuplicateFinder.FindAsync(cloud);
            Assert.Empty(explicitRoot.Groups);
            Assert.True(explicitRoot.Truncated);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Unique_files_produce_no_groups()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sg-nodupes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(dir, "one.bin"), new byte[50 * 1024]);
            await File.WriteAllBytesAsync(Path.Combine(dir, "two.bin"), Enumerable.Range(0, 50 * 1024).Select(i => (byte)i).ToArray());

            var result = await DuplicateFinder.FindAsync(dir);
            Assert.Empty(result.Groups);
            Assert.Equal(2, result.FilesScanned);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* best effort */ }
        }
    }
}

/// <summary>Leftover detection is an advisory hint, never a disposal claim.</summary>
public sealed class UninstallLeftoverScanTests
{
    [Fact]
    public void Unclaimed_folders_are_reported_and_claimed_folders_are_not()
    {
        var root = Path.Combine(Path.GetTempPath(), "sg-left-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Contoso Editor"));
            Directory.CreateDirectory(Path.Combine(root, "MysteryFolder"));
            var apps = new[]
            {
                new AppInventoryItem("Contoso Editor", "Contoso", "1.0", @"C:\x", 1, null, "unins", false, "ARP")
            };

            var hits = UninstallLeftoverScan.Find(apps, root);

            Assert.Contains(hits, h => h.EndsWith("MysteryFolder"));
            Assert.DoesNotContain(hits, h => h.EndsWith("Contoso Editor"));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }
}
