using Emuwren.Core.Env;

namespace Emuwren.Core.Java;

/// <summary>One JDK found on disk.</summary>
/// <param name="Path">Its home directory.</param>
/// <param name="Vendor">Friendly distributor name, or null if it couldn't be told.</param>
/// <param name="Version">Its version, or null if the <c>release</c> file didn't give one.</param>
public sealed record JavaInstallation(string Path, string? Vendor, JavaVersion? Version)
{
    /// <summary>A one-line label — "Eclipse Temurin 17.0.9", or "Java 21", or a bare "JDK" when nothing
    /// beyond its presence could be read.</summary>
    public string Label => (Vendor, Version?.Display) switch
    {
        ({ Length: > 0 } vendor, { Length: > 0 } version) => $"{vendor} {version}",
        ({ Length: > 0 } vendor, _) => vendor,
        (_, { Length: > 0 } version) => $"Java {version}",
        _ => "JDK",
    };
}

/// <summary>Another java-related environment variable that's set — <c>JDK_HOME</c> or <c>JRE_HOME</c>.</summary>
/// <param name="Name">The variable name.</param>
/// <param name="Value">Its effective value.</param>
/// <param name="AgreesWithJavaHome"><c>JAVA_HOME</c> is set and points at the same place. When false, the
/// two disagree, which some tools resolve differently — worth flagging.</param>
public sealed record JavaVar(string Name, string Value, bool AgreesWithJavaHome);

/// <summary>
/// The state of Java on the machine, as one snapshot, in the same spirit as
/// <see cref="EnvironmentReport"/>: effective values, each carrying the scope it came from, and every
/// field a question a user might ask rather than a raw dump.
/// </summary>
/// <param name="JavaHome">The effective <c>JAVA_HOME</c>, or null if set nowhere.</param>
/// <param name="JavaHomeScope">Which scope that value came from.</param>
/// <param name="JavaHomeExists">The directory it names is actually there.</param>
/// <param name="JavaHomeIsJdk">It contains <c>bin\java.exe</c> — so it's a JDK, not just some folder.</param>
/// <param name="JavaHomeVersion">The version read from its <c>release</c> file, or null.</param>
/// <param name="JavaHomeVendor">Its distributor, or null.</param>
/// <param name="RuntimePath">The <c>java.exe</c> the <c>PATH</c> resolves to, or null if none is on it.</param>
/// <param name="RuntimeVersion">That runtime's version, or null.</param>
/// <param name="RuntimeVendor">That runtime's distributor, or null.</param>
/// <param name="Installed">Every JDK found on disk, newest feature release first.</param>
/// <param name="OtherVars">Other java variables that happen to be set.</param>
public sealed record JavaReport(
    string? JavaHome,
    VariableScope JavaHomeScope,
    bool JavaHomeExists,
    bool JavaHomeIsJdk,
    JavaVersion? JavaHomeVersion,
    string? JavaHomeVendor,
    string? RuntimePath,
    JavaVersion? RuntimeVersion,
    string? RuntimeVendor,
    IReadOnlyList<JavaInstallation> Installed,
    IReadOnlyList<JavaVar> OtherVars)
{
    /// <summary><c>java</c> resolves to something on the <c>PATH</c>.</summary>
    public bool RuntimeOnPath => RuntimePath is { Length: > 0 };

    /// <summary><c>JAVA_HOME</c> is set somewhere.</summary>
    public bool JavaHomeSet => JavaHome is { Length: > 0 };

    /// <summary>Its value comes from a machine-wide setting, so Emuwren couldn't edit it without elevation.</summary>
    public bool JavaHomeIsMachineWide => JavaHomeScope == VariableScope.Machine;
}
