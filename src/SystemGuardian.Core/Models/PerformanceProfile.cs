namespace SystemGuardian.Core.Models;

/// <summary>The performance profiles the product ships with.</summary>
public enum PerformanceProfile
{
    SmartAdaptive,
    MaximumPerformance,
    EverydayBalanced,
    VideoProduction,
    SoftwareDevelopment,
    Trading,
    Gaming,
    BatterySaver,
    SilentThermal,
    AutomaticMaintenance,
    Custom
}

/// <summary>Static metadata describing a profile's intent and behavior.</summary>
public sealed record ProfileDefinition(
    PerformanceProfile Profile,
    string Name,
    string Description,
    IReadOnlyList<string> ProtectedProcesses,
    IReadOnlyList<string> ProtectedApps,
    bool PreferMaxPerformance,
    bool ThrottleBackground,
    bool ProtectBattery,
    string? SuggestedPowerPlan)
{
    public static IReadOnlyList<ProfileDefinition> All { get; } = new[]
    {
        new ProfileDefinition(PerformanceProfile.SmartAdaptive, "Smart Adaptive",
            "Continuously balances performance and efficiency based on detected workload.",
            new[] { "devenv", "msbuild", "code", "node", "python", "git", "docker", "chrome", "firefox", "trading", "unreal", "blender" },
            Array.Empty<string>(), false, true, false, null),

        new ProfileDefinition(PerformanceProfile.MaximumPerformance, "Maximum Performance",
            "Holds clocks high and minimizes background interference for benchmark-style loads.",
            Array.Empty<string>(), Array.Empty<string>(), true, false, false, "High performance"),

        new ProfileDefinition(PerformanceProfile.EverydayBalanced, "Everyday Balanced",
            "Default balanced behavior for general productivity.",
            new[] { "code", "outlook", "teams", "chrome" }, Array.Empty<string>(), false, true, false, "Balanced"),

        new ProfileDefinition(PerformanceProfile.VideoProduction, "Video Production & Rendering",
            "Protects editors, encoders and render tools from inappropriate optimization.",
            new[] { "premierepro", "aftereffects", "resolve", "nuke", "blender", "maya", "encoder", "handbrake" },
            new[] { "Adobe Premiere Pro", "DaVinci Resolve", "Blender" }, false, false, false, "High performance"),

        new ProfileDefinition(PerformanceProfile.SoftwareDevelopment, "Software Development",
            "Keeps compilers, runtimes, databases and dev servers protected and responsive.",
            new[] { "devenv", "msbuild", "dotnet", "node", "python", "git", "docker", "code", "vim", "postgres", "mongod", "sqlservr" },
            new[] { "Visual Studio", "Node.js", "Python", "Docker Desktop", "Conda" }, false, false, false, "Balanced"),

        new ProfileDefinition(PerformanceProfile.Trading, "Trading & Financial",
            "Never interrupts trading terminals, market data feeds or order routing.",
            new[] { "trading", "thinkorswim", "tws", "metatrader", "cqg", "bloomberg", "excel" },
            new[] { "MetaTrader", "ThinkOrSwim", "Trading Technologies" }, false, false, false, "High performance"),

        new ProfileDefinition(PerformanceProfile.Gaming, "Gaming",
            "Suppresses background maintenance and notifications during play.",
            new[] { "steam", "epicgameslauncher", "battle.net", "origin", "xbox", "game" },
            new[] { "Steam", "Epic Games Launcher" }, true, false, false, "High performance"),

        new ProfileDefinition(PerformanceProfile.BatterySaver, "Battery Saver",
            "Aggressively reduces background activity and protects battery health.",
            Array.Empty<string>(), Array.Empty<string>(), false, true, true, "Power saver"),

        new ProfileDefinition(PerformanceProfile.SilentThermal, "Silent & Thermal Protection",
            "Caps sustained load and pauses maintenance when thermals are high.",
            Array.Empty<string>(), Array.Empty<string>(), false, true, true, "Balanced"),

        new ProfileDefinition(PerformanceProfile.AutomaticMaintenance, "Automatic Maintenance",
            "Runs safe, scheduled, reversible maintenance during idle windows.",
            Array.Empty<string>(), Array.Empty<string>(), false, true, false, null),

        new ProfileDefinition(PerformanceProfile.Custom, "Custom",
            "User-defined profile with explicit protection lists.",
            Array.Empty<string>(), Array.Empty<string>(), false, false, false, null),
    };

    public static ProfileDefinition For(PerformanceProfile profile) =>
        All.FirstOrDefault(p => p.Profile == profile)
        ?? All.First(p => p.Profile == PerformanceProfile.SmartAdaptive);
}
