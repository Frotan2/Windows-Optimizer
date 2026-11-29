using Microsoft.Win32;
using SystemGuardian.Core.Platform.Windows;
using Xunit;

namespace SystemGuardian.Windows.Tests;
public sealed class StartupManagerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "GuardianStartup-" + Guid.NewGuid().ToString("N"));
    private const string Command = @"C:\Optional\Example.exe -silent";
    private sealed class Fake : IStartupValues
    {
        internal readonly Dictionary<string, StartupValue> Values = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> Names() => Values.Keys.ToArray();
        public StartupValue? Read(string name) => Values.GetValueOrDefault(name);
        public void Delete(string name) => Values.Remove(name);
        public void Set(string name, StartupValue value) => Values.Add(name, value);
    }
    private StartupManager Manager(Fake f) => new(f, _dir, new(StringComparer.OrdinalIgnoreCase) { ["Example"] = new[] { Command } });
    private static Fake Fixture()
    {
        var f = new Fake();
        f.Values.Add("Example", new(Command, RegistryValueKind.String));
        f.Values.Add("Protected", new("protected.exe", RegistryValueKind.String));
        return f;
    }
    [Fact]
    public void Selected_value_is_removed_and_restored_across_restart()
    {
        var f = Fixture(); var m = Manager(f);
        var entry = Assert.Single(m.List().Where(x => x.Eligible));
        m.Disable(entry, true);
        Assert.Null(f.Read("Example"));
        Assert.NotNull(f.Read("Protected"));
        m = Manager(f);
        Assert.True(Assert.Single(m.List().Where(x => x.Name == "Example")).Saved);
        m.Restore("Example", true);
        Assert.Equal(Command, f.Read("Example")?.Command);
        Assert.False(Assert.Single(m.List().Where(x => x.Name == "Example")).Saved);
    }
    [Fact]
    public void Unknown_command_and_missing_approval_are_blocked()
    {
        var f = Fixture(); var m = Manager(f); var entry = Assert.Single(m.List().Where(x => x.Eligible));
        Assert.Throws<InvalidOperationException>(() => m.Disable(entry, false));
        f.Values["Example"] = new("different.exe", RegistryValueKind.String);
        Assert.Throws<InvalidOperationException>(() => m.Disable(entry, true));
        Assert.NotNull(f.Read("Example"));
        Assert.Throws<InvalidOperationException>(() => m.Disable(new("Protected", "protected.exe", true, false, ""), true));
    }
    [Fact]
    public void External_recreation_is_not_overwritten()
    {
        var f = Fixture(); var m = Manager(f);
        m.Disable(Assert.Single(m.List().Where(x => x.Eligible)), true);
        f.Values["Example"] = new("external.exe", RegistryValueKind.String);
        Assert.Throws<InvalidOperationException>(() => m.Restore("Example", true));
        Assert.Equal("external.exe", f.Read("Example")?.Command);
        Assert.True(Assert.Single(m.List().Where(x => x.Name == "Example")).Saved);
    }
    [Fact]
    public void Expandable_and_unknown_values_are_review_only()
    {
        var f = Fixture(); f.Values["Example"] = new(Command, RegistryValueKind.ExpandString);
        Assert.All(Manager(f).List(), x => Assert.False(x.Eligible));
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}
