using Emuwren.Core.Java;

namespace Emuwren.Core.Doctor;

/// <summary>
/// Turns a <see cref="JavaReport"/> into Home rows. Kept apart from <see cref="DoctorService"/> so the
/// wording and states can be tested against a hand-built report without standing up the whole service graph.
///
/// No row offers a fix and none is ever a <see cref="CheckState.Problem"/>: Emuwren manages the Android SDK,
/// not the JDK, so it says what's there and warns when it's too old, but never lights the nav badge over
/// something it can't install or change.
/// </summary>
public static class JavaChecks
{
    public const string JavaRuntimeId = "java.runtime";
    public const string JavaHomeId = "java.home";
    public const string JavaInstalledId = "java.installed";

    /// <summary>
    /// The Java feature release Android's current command-line tools expect. <c>sdkmanager</c> and
    /// <c>avdmanager</c> in recent <c>cmdline-tools</c> want 17; older JDKs may run but complain or fail.
    /// A moving target — kept here as one line to change when the tools raise the bar again.
    /// </summary>
    public const int MinimumForAndroid = 17;

    public static IReadOnlyList<DoctorCheck> For(JavaReport java)
    {
        var checks = new List<DoctorCheck> { Runtime(java), Home(java), Installed(java) };
        foreach (var extra in java.OtherVars)
            checks.Add(OtherVar(extra, java.JavaHomeSet));
        return checks;
    }

    static DoctorCheck Runtime(JavaReport java)
    {
        if (!java.RuntimeOnPath)
            return new DoctorCheck(JavaRuntimeId, "Java runtime", CheckState.Warning,
                "No java on your PATH, so Android's command-line tools and Gradle can't launch a JDK from a terminal.");

        var label = Describe(java.RuntimeVendor, java.RuntimeVersion);

        if (java.RuntimeVersion is { } version && !version.AtLeast(MinimumForAndroid))
            return new DoctorCheck(JavaRuntimeId, "Java runtime", CheckState.Warning,
                $"{label} on your PATH — older than the Java {MinimumForAndroid} Android's command-line tools now want:",
                CheckFix.None, java.RuntimePath);

        return new DoctorCheck(JavaRuntimeId, "Java runtime", CheckState.Ok,
            $"{label} on your PATH, at:", CheckFix.None, java.RuntimePath);
    }

    static DoctorCheck Home(JavaReport java)
    {
        if (!java.JavaHomeSet)
            return new DoctorCheck(JavaHomeId, "JAVA_HOME", CheckState.Warning,
                "Not set. Gradle and some Android tooling read it to pick a JDK; without it they fall back to "
                + "whatever java is first on the PATH.");

        var scope = java.JavaHomeIsMachineWide ? " (set for the whole machine)" : "";

        if (!java.JavaHomeExists)
            return new DoctorCheck(JavaHomeId, "JAVA_HOME", CheckState.Warning,
                $"Set, but that folder doesn't exist{scope}:", CheckFix.None, java.JavaHome);

        if (!java.JavaHomeIsJdk)
            return new DoctorCheck(JavaHomeId, "JAVA_HOME", CheckState.Warning,
                $"That folder exists but isn't a JDK — no bin\\java.exe in it{scope}:", CheckFix.None, java.JavaHome);

        var scopePhrase = java.JavaHomeIsMachineWide ? "Set for the whole machine" : "Set for your user";

        if (java.JavaHomeVersion is { } version && !version.AtLeast(MinimumForAndroid))
            return new DoctorCheck(JavaHomeId, "JAVA_HOME", CheckState.Warning,
                $"{scopePhrase} to {Describe(java.JavaHomeVendor, java.JavaHomeVersion)}, older than the "
                + $"Java {MinimumForAndroid} Android's command-line tools want. It points at:",
                CheckFix.None, java.JavaHome);

        var known = java.JavaHomeVersion is not null ? $", {Describe(java.JavaHomeVendor, java.JavaHomeVersion)}" : "";
        return new DoctorCheck(JavaHomeId, "JAVA_HOME", CheckState.Ok,
            $"{scopePhrase}{known}. It points at:", CheckFix.None, java.JavaHome);
    }

    static DoctorCheck Installed(JavaReport java)
    {
        if (java.Installed.Count == 0)
            return new DoctorCheck(JavaInstalledId, "Installed JDKs", CheckState.Warning,
                "None found in the usual install locations. Android's command-line tools need one — install a "
                + $"Java {MinimumForAndroid}+ JDK (Eclipse Temurin, Microsoft, or Amazon Corretto are all free).");

        var bullets = java.Installed.Select(j => $"• {j.Label} — {j.Path}").ToArray();
        var newest = java.Installed.Max(j => j.Version?.Feature ?? 0);

        // Warn only when even the best one is too old — a machine with both a 21 and an 8 is fine.
        if (newest > 0 && newest < MinimumForAndroid)
            return new DoctorCheck(JavaInstalledId, "Installed JDKs", CheckState.Warning,
                $"{Plural(java.Installed.Count)} installed, but the newest is Java {newest} — older than the "
                + $"Java {MinimumForAndroid} Android's command-line tools want:",
                CheckFix.None, Path: null, Bullets: bullets);

        return new DoctorCheck(JavaInstalledId, "Installed JDKs", CheckState.Ok,
            java.Installed.Count == 1 ? "One JDK installed:" : $"{java.Installed.Count} installed, newest first:",
            CheckFix.None, Path: null, Bullets: bullets);
    }

    static DoctorCheck OtherVar(JavaVar variable, bool javaHomeSet)
    {
        var id = "java.var." + variable.Name.ToLowerInvariant();

        if (!javaHomeSet)
            return new DoctorCheck(id, variable.Name, CheckState.Warning,
                "Set, but JAVA_HOME isn't — some tools read one and some the other, so they can disagree. It points at:",
                CheckFix.None, variable.Value);

        if (variable.AgreesWithJavaHome)
            return new DoctorCheck(id, variable.Name, CheckState.Ok,
                "Also set, to the same place as JAVA_HOME:", CheckFix.None, variable.Value);

        return new DoctorCheck(id, variable.Name, CheckState.Warning,
            "Set, and it points somewhere other than JAVA_HOME. Tools differ on which one wins:",
            CheckFix.None, variable.Value);
    }

    /// <summary>"Eclipse Temurin 17.0.9", or "Java 17.0.9" without a vendor, or a bare "Java".</summary>
    static string Describe(string? vendor, JavaVersion? version)
        => (vendor, version?.Display) switch
        {
            ({ Length: > 0 } name, { Length: > 0 } ver) => $"{name} {ver}",
            (_, { Length: > 0 } ver) => $"Java {ver}",
            ({ Length: > 0 } name, _) => name,
            _ => "Java",
        };

    static string Plural(int n) => n == 1 ? "One JDK" : $"{n} JDKs";
}
