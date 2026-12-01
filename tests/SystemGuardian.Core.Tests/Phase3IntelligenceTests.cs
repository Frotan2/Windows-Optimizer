using SystemGuardian.Core.Decisions;
using SystemGuardian.Core.Intelligence;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

/// <summary>
/// Phase 3: unified intelligence engine. Every diagnosis must state root cause,
/// actual impact, confidence, proposed action, risk, reversibility and a
/// measurable outcome — and must never fabricate measurements.
/// </summary>
public class Phase3IntelligenceTests
{
    private static DecisionEngine Engine() =>
        new(DecisionEngine.DefaultRules(), NullLogger<DecisionEngine>.Instance);

    /// <summary>Fixture that triggers every seed rule at once.</summary>
    private static SystemSnapshot RichSnapshot() => TestData.Snapshot(
        metrics: new[]
        {
            TestData.Measured(MetricKind.RamUsedPercent, 91.5, "%"),
            TestData.Measured(MetricKind.GpuMemoryMB, 7800, "MiB"),
            TestData.Measured(MetricKind.GpuMemoryTotalMB, 8192, "MiB"),
            TestData.Measured(MetricKind.CpuTemperatureCelsius, 95, "°C")
        },
        apps: new[]
        {
            new AppInventoryItem("Foo", "Acme", "1.0", @"C:\Foo1", 100, null, "msiexec /x", false, "ARP"),
            new AppInventoryItem("Foo", "Acme", "2.0", @"C:\Foo2", 120, null, "msiexec /x", false, "ARP")
        },
        startup: new[]
        {
            new StartupItem("Spotify", "spotify.exe", "HKCU\\Run", "user", "High", true),
            new StartupItem("MysteryTool", "mystery.exe", "HKCU\\Run", "user", "Unspecified", true)
        },
        processes: new[] { new ProcessInfo(10, "chrome", 400, 60, @"C:\chrome.exe") },
        disks: new[] { new DiskInfo("C:", 500L * 1024 * 1024 * 1024, 4L * 1024 * 1024 * 1024, null, "Healthy", true) },
        battery: new BatteryInfo(MetricConfidence.Measured, 50, 72, 400, "Balanced", false),
        projects: new[]
        {
            new ProjectInfo("MyApp", @"C:\Users\u\source\MyApp", "git",
                DateTimeOffset.UtcNow.AddDays(-1), ActiveRecently: true)
        });

    [Fact]
    public async Task Every_diagnosis_states_all_seven_required_fields()
    {
        var recs = await Engine().AnalyzeAsync(RichSnapshot(), new ProtectionList());

        // The fixture must actually exercise the pipeline (guards against a
        // silently empty run passing vacuously).
        Assert.True(recs.Count >= 8, $"expected broad rule coverage, got {recs.Count}");

        foreach (var r in recs)
        {
            // 1. root cause
            Assert.False(string.IsNullOrWhiteSpace(r.Reason), $"{r.Id}: missing root cause");
            // 2. actual impact
            Assert.False(string.IsNullOrWhiteSpace(r.ActualImpact), $"{r.Id}: missing actual impact");
            // 3. confidence
            Assert.True(Enum.IsDefined(r.Confidence), $"{r.Id}: undefined confidence");
            // 4. proposed action (executable plan or an explicit safe alternative)
            Assert.True(r.ProposedAction is not null || !string.IsNullOrWhiteSpace(r.SafeAlternative),
                $"{r.Id}: missing proposed action");
            // 5. risk
            Assert.True(Enum.IsDefined(r.Risk), $"{r.Id}: undefined risk");
            // 6. reversibility
            Assert.True(Enum.IsDefined(r.Reversibility), $"{r.Id}: undefined reversibility");
            // 7. measurable outcome
            Assert.False(string.IsNullOrWhiteSpace(r.MeasurableOutcome), $"{r.Id}: missing measurable outcome");
            // supporting evidence must exist too
            Assert.NotEmpty(r.Evidence);
        }
    }

    [Fact]
    public async Task Rule_coverage_includes_gpu_thermal_and_project_diagnoses()
    {
        var recs = await Engine().AnalyzeAsync(RichSnapshot(), new ProtectionList());
        Assert.Contains(recs, r => r.Title.Contains("GPU"));
        Assert.Contains(recs, r => r.Category == RecommendationCategory.Thermal);
        Assert.Contains(recs, r => r.Title.Contains("project"));
        Assert.Contains(recs, r => r.Category == RecommendationCategory.Battery);
        Assert.Contains(recs, r => r.Category == RecommendationCategory.Storage);
    }

    [Fact]
    public void Gpu_rule_requires_measured_evidence()
    {
        var pressured = TestData.Snapshot(metrics: new[]
        {
            TestData.Measured(MetricKind.GpuMemoryMB, 7800, "MiB"),
            TestData.Measured(MetricKind.GpuMemoryTotalMB, 8192, "MiB")
        });
        var recs = new GpuPressureRule().Evaluate(pressured, new ProtectionList());
        var rec = Assert.Single(recs);
        Assert.Contains("7800", rec.ActualImpact);
        Assert.False(string.IsNullOrWhiteSpace(rec.MeasurableOutcome));

        var comfortable = TestData.Snapshot(metrics: new[]
        {
            TestData.Measured(MetricKind.GpuMemoryMB, 1000, "MiB"),
            TestData.Measured(MetricKind.GpuMemoryTotalMB, 8192, "MiB"),
            TestData.Measured(MetricKind.GpuUsagePercent, 12, "%")
        });
        Assert.Empty(new GpuPressureRule().Evaluate(comfortable, new ProtectionList()));
    }

    [Fact]
    public void Gpu_rule_never_fires_on_unavailable_sensors()
    {
        var noGpu = TestData.Snapshot(metrics: new[]
        {
            MetricSample.Unsupported(MetricKind.GpuMemoryMB, "test"),
            MetricSample.Unsupported(MetricKind.GpuMemoryTotalMB, "test"),
            MetricSample.Unsupported(MetricKind.GpuUsagePercent, "test")
        });
        Assert.Empty(new GpuPressureRule().Evaluate(noGpu, new ProtectionList()));
    }

    [Fact]
    public void Thermal_rule_fires_only_on_measured_heat()
    {
        var hot = TestData.Snapshot(metrics: new[] { TestData.Measured(MetricKind.CpuTemperatureCelsius, 95, "°C") });
        var rec = Assert.Single(new ThermalRule().Evaluate(hot, new ProtectionList()));
        Assert.Contains("95", rec.ActualImpact);

        var warm = TestData.Snapshot(metrics: new[] { TestData.Measured(MetricKind.CpuTemperatureCelsius, 61, "°C") });
        Assert.Empty(new ThermalRule().Evaluate(warm, new ProtectionList()));

        var noSensor = TestData.Snapshot(metrics: new[] { MetricSample.Unavailable(MetricKind.CpuTemperatureCelsius, "test") });
        Assert.Empty(new ThermalRule().Evaluate(noSensor, new ProtectionList()));
    }

    [Fact]
    public void Project_rule_requires_storage_pressure_plus_recent_activity()
    {
        var pressuredDisk = new[] { new DiskInfo("C:", 500L * 1024 * 1024 * 1024, 4L * 1024 * 1024 * 1024, null, "Healthy", true) };
        var activeProject = new[]
        {
            new ProjectInfo("MyApp", @"C:\u\source\MyApp", "git", DateTimeOffset.UtcNow.AddDays(-1), ActiveRecently: true)
        };
        var staleProject = new[]
        {
            new ProjectInfo("OldThing", @"C:\u\source\OldThing", "git", DateTimeOffset.UtcNow.AddDays(-120), ActiveRecently: false)
        };

        var fires = new ProjectActivityRule().Evaluate(
            TestData.Snapshot(disks: pressuredDisk, projects: activeProject), new ProtectionList());
        Assert.Single(fires);

        var staleOnly = new ProjectActivityRule().Evaluate(
            TestData.Snapshot(disks: pressuredDisk, projects: staleProject), new ProtectionList());
        Assert.Empty(staleOnly);

        var healthyDisk = new[] { new DiskInfo("C:", 500L * 1024 * 1024 * 1024, 300L * 1024 * 1024 * 1024, null, "Healthy", true) };
        var noPressure = new ProjectActivityRule().Evaluate(
            TestData.Snapshot(disks: healthyDisk, projects: activeProject), new ProtectionList());
        Assert.Empty(noPressure);
    }

    [Fact]
    public void Project_scanner_detects_marked_projects_read_only_and_bounded()
    {
        var root = Path.Combine(Path.GetTempPath(), "sg-projects-" + Guid.NewGuid().ToString("N"));
        try
        {
            var gitProj = Directory.CreateDirectory(Path.Combine(root, "source", "app"));
            Directory.CreateDirectory(Path.Combine(gitProj.FullName, ".git"));
            var nodeProj = Directory.CreateDirectory(Path.Combine(root, "Desktop", "web"));
            File.WriteAllText(Path.Combine(nodeProj.FullName, "package.json"), "{}");

            // Generated dependency must NOT be reported as a project.
            var dep = Directory.CreateDirectory(Path.Combine(nodeProj.FullName, "node_modules", "pkg"));
            File.WriteAllText(Path.Combine(dep.FullName, "package.json"), "{}");

            var projects = ProjectScanner.Scan(root);

            Assert.Contains(projects, p => p.Name == "app" && p.Kind == "git");
            Assert.Contains(projects, p => p.Name == "web" && p.Kind == "node");
            Assert.DoesNotContain(projects, p => p.Path.Contains("node_modules"));
            Assert.All(projects, p => Assert.True(p.ActiveRecently)); // freshly written
            // read-only: only marker files we created still exist
            Assert.True(File.Exists(Path.Combine(nodeProj.FullName, "package.json")));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Project_scanner_reports_empty_for_roots_without_projects()
    {
        var root = Path.Combine(Path.GetTempPath(), "sg-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.Empty(ProjectScanner.Scan(root));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }
}
