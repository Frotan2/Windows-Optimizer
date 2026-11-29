using System.Runtime.InteropServices;
using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;

public sealed class SafeTempCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "GuardianFixture-" + Guid.NewGuid().ToString("N"));

    public SafeTempCleanerTests() => Directory.CreateDirectory(_root);

    private string Make(string name, bool old = true)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, "fixture data only");
        if (old) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        return path;
    }

    [Fact]
    public void Only_selected_eligible_files_are_deleted_and_readback_verified()
    {
        var selected = Make("chosen.tmp");
        var unselected = Make("keep.temp");
        var recent = Make("recent.tmp", false);
        var document = Make("keep.txt");
        Directory.CreateDirectory(Path.Combine(_root, "nested"));
        var nested = Make(@"nested\keep.tmp");
        var cleaner = new SafeTempCleaner(_root);
        var preview = cleaner.Preview();
        Assert.Equal(2, preview.Items.Count);
        var item = Assert.Single(preview.Items.Where(x => x.Name == "chosen.tmp"));
        var result = cleaner.DeleteSelected(preview, new[] { item }, true);
        Assert.Equal(1, result.Deleted);
        Assert.True(result.DeletedLogicalBytes > 0);
        Assert.False(File.Exists(selected));
        Assert.True(File.Exists(unselected));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(document));
        Assert.True(File.Exists(nested));
        Assert.Throws<InvalidOperationException>(() => cleaner.DeleteSelected(preview, new[] { item }, true));
    }

    [Fact]
    public void No_confirmation_means_no_deletion()
    {
        var file = Make("keep.tmp");
        var cleaner = new SafeTempCleaner(_root);
        var preview = cleaner.Preview();
        Assert.Throws<InvalidOperationException>(() => cleaner.DeleteSelected(preview, preview.Items, false));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Changed_file_after_preview_is_not_deleted()
    {
        var path = Make("changed.tmp");
        var cleaner = new SafeTempCleaner(_root);
        var preview = cleaner.Preview();
        Assert.Single(preview.Items);
        File.AppendAllText(path, "changed");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        var result = cleaner.DeleteSelected(preview, preview.Items, true);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(1, result.Skipped);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Replaced_file_with_same_size_and_timestamp_is_not_deleted()
    {
        var path = Make("replaced.tmp");
        var cleaner = new SafeTempCleaner(_root);
        var preview = cleaner.Preview();
        var old = File.GetLastWriteTimeUtc(path);
        File.Move(path, Path.Combine(_root, "original.txt"));
        File.WriteAllText(path, "fixture data only");
        File.SetLastWriteTimeUtc(path, old);
        var result = cleaner.DeleteSelected(preview, preview.Items, true);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(1, result.Skipped);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Newly_locked_file_is_not_deleted()
    {
        var path = Make("locked.tmp");
        var cleaner = new SafeTempCleaner(_root);
        var preview = cleaner.Preview();
        Assert.Single(preview.Items);
        using var lockHandle = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var result = cleaner.DeleteSelected(preview, preview.Items, true);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(1, result.Skipped);
        Assert.True(lockHandle.Length > 0);
    }

    [Fact]
    public void Read_only_and_hard_linked_files_are_not_candidates()
    {
        var readOnly = Make("readonly.tmp");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var original = Make("original.tmp");
        var alias = Path.Combine(_root, "alias.tmp");
        Assert.True(CreateHardLinkW(alias, original, IntPtr.Zero), $"CreateHardLink: {Marshal.GetLastWin32Error()}");
        var preview = new SafeTempCleaner(_root).Preview();
        Assert.Empty(preview.Items);
        Assert.True(File.Exists(original));
        Assert.True(File.Exists(alias));
        Assert.True(File.Exists(readOnly));
    }

    [Fact]
    public void Different_preview_and_forged_path_are_rejected()
    {
        Make("chosen.tmp");
        var cleaner = new SafeTempCleaner(_root);
        var preview = cleaner.Preview();
        var original = Assert.Single(preview.Items);
        var forged = new TempCleanupCandidate(@"..\outside.tmp", original.Identity);
        Assert.Throws<InvalidOperationException>(() => cleaner.DeleteSelected(preview, new[] { forged }, true));
        var fresh = cleaner.Preview();
        Assert.Throws<InvalidOperationException>(() => cleaner.DeleteSelected(preview, preview.Items, true));
        Assert.Single(fresh.Items);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newName, string existingName, IntPtr security);

    public void Dispose()
    {
        foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
