using Emuwren.Core.Doctor;
using Emuwren.Core.Env;
using Emuwren.Core.Java;

namespace Emuwren.Tests.Doctor;

public class DoctorJavaTests
{
    static JavaReport Report(
        string? javaHome = null, VariableScope scope = VariableScope.NotSet,
        bool javaHomeExists = false, bool javaHomeIsJdk = false,
        JavaVersion? javaHomeVersion = null, string? javaHomeVendor = null,
        string? runtimePath = null, JavaVersion? runtimeVersion = null, string? runtimeVendor = null,
        IReadOnlyList<JavaInstallation>? installed = null,
        IReadOnlyList<JavaVar>? otherVars = null)
        => new(javaHome, scope, javaHomeExists, javaHomeIsJdk, javaHomeVersion, javaHomeVendor,
               runtimePath, runtimeVersion, runtimeVendor, installed ?? [], otherVars ?? []);

    static DoctorCheck Check(JavaReport report, string id) => JavaChecks.For(report).Single(c => c.Id == id);

    static JavaInstallation Jdk(string path, string vendor, string version)
        => new(path, vendor, JavaVersion.Parse(version));

    // --- Runtime ---

    [Fact]
    public void A_modern_runtime_on_the_path_is_ok()
    {
        var check = Check(Report(
            runtimePath: @"C:\jdk-17\bin\java.exe",
            runtimeVersion: JavaVersion.Parse("17.0.9"), runtimeVendor: "Eclipse Temurin"), JavaChecks.JavaRuntimeId);

        Assert.Equal(CheckState.Ok, check.State);
        Assert.Contains("Eclipse Temurin 17.0.9 on your PATH", check.Detail);
        Assert.Equal(@"C:\jdk-17\bin\java.exe", check.Path);
    }

    [Fact]
    public void An_old_runtime_on_the_path_warns()
    {
        var check = Check(Report(
            runtimePath: @"C:\jdk-11\bin\java.exe",
            runtimeVersion: JavaVersion.Parse("11.0.20")), JavaChecks.JavaRuntimeId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains($"older than the Java {JavaChecks.MinimumForAndroid}", check.Detail);
    }

    [Fact]
    public void No_runtime_on_the_path_warns()
    {
        var check = Check(Report(), JavaChecks.JavaRuntimeId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("No java on your PATH", check.Detail);
    }

    // --- JAVA_HOME ---

    [Fact]
    public void An_unset_java_home_warns()
    {
        var check = Check(Report(), JavaChecks.JavaHomeId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("Not set", check.Detail);
    }

    [Fact]
    public void A_valid_modern_java_home_is_ok()
    {
        var check = Check(Report(
            javaHome: @"C:\jdk-17", scope: VariableScope.User, javaHomeExists: true, javaHomeIsJdk: true,
            javaHomeVersion: JavaVersion.Parse("17.0.9"), javaHomeVendor: "Eclipse Temurin"), JavaChecks.JavaHomeId);

        Assert.Equal(CheckState.Ok, check.State);
        Assert.Contains("Set for your user", check.Detail);
        Assert.Equal(@"C:\jdk-17", check.Path);
    }

    [Fact]
    public void An_old_java_home_warns()
    {
        var check = Check(Report(
            javaHome: @"C:\jdk-8", scope: VariableScope.User, javaHomeExists: true, javaHomeIsJdk: true,
            javaHomeVersion: JavaVersion.Parse("1.8.0_202")), JavaChecks.JavaHomeId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains($"older than the Java {JavaChecks.MinimumForAndroid}", check.Detail);
    }

    [Fact]
    public void A_java_home_that_isnt_a_jdk_warns()
    {
        var check = Check(Report(
            javaHome: @"C:\wrong", scope: VariableScope.User, javaHomeExists: true, javaHomeIsJdk: false),
            JavaChecks.JavaHomeId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("isn't a JDK", check.Detail);
    }

    // --- Installed JDKs ---

    [Fact]
    public void No_installed_jdks_warns()
    {
        var check = Check(Report(), JavaChecks.JavaInstalledId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("None found", check.Detail);
    }

    [Fact]
    public void Installed_jdks_are_listed_as_bullets()
    {
        var check = Check(Report(installed:
        [
            Jdk(@"C:\Program Files\Microsoft\jdk-21", "Microsoft", "21.0.1"),
            Jdk(@"C:\Program Files\Eclipse Adoptium\jdk-17", "Eclipse Temurin", "17.0.9"),
        ]), JavaChecks.JavaInstalledId);

        Assert.Equal(CheckState.Ok, check.State);
        Assert.True(check.HasBullets);
        Assert.Equal(2, check.Bullets!.Count);
        Assert.Contains("Microsoft 21.0.1", check.Bullets[0]);
        Assert.Contains(@"C:\Program Files\Microsoft\jdk-21", check.Bullets[0]);
        Assert.Contains("2 installed", check.Detail);
    }

    [Fact]
    public void All_installed_jdks_being_old_warns()
    {
        var check = Check(Report(installed:
            [Jdk(@"C:\jdk-8", "Oracle", "1.8.0_202")]), JavaChecks.JavaInstalledId);

        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("newest is Java 8", check.Detail);
        Assert.True(check.HasBullets);
    }

    [Fact]
    public void One_modern_jdk_among_old_ones_is_fine()
    {
        var check = Check(Report(installed:
        [
            Jdk(@"C:\jdk-21", "Microsoft", "21.0.1"),
            Jdk(@"C:\jdk-8", "Oracle", "1.8.0_202"),
        ]), JavaChecks.JavaInstalledId);

        Assert.Equal(CheckState.Ok, check.State);
    }

    // --- JDK_HOME / JRE_HOME ---

    [Fact]
    public void An_agreeing_other_variable_is_ok()
    {
        var report = Report(javaHome: @"C:\jdk-17", scope: VariableScope.User,
            otherVars: [new JavaVar("JDK_HOME", @"C:\jdk-17", AgreesWithJavaHome: true)]);

        var check = Check(report, "java.var.jdk_home");
        Assert.Equal(CheckState.Ok, check.State);
        Assert.Contains("same place as JAVA_HOME", check.Detail);
    }

    [Fact]
    public void A_disagreeing_other_variable_warns()
    {
        var report = Report(javaHome: @"C:\jdk-17", scope: VariableScope.User,
            otherVars: [new JavaVar("JDK_HOME", @"C:\other", AgreesWithJavaHome: false)]);

        var check = Check(report, "java.var.jdk_home");
        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("other than JAVA_HOME", check.Detail);
    }

    [Fact]
    public void An_other_variable_set_while_java_home_is_not_warns()
    {
        var report = Report(otherVars: [new JavaVar("JRE_HOME", @"C:\jre", AgreesWithJavaHome: false)]);

        var check = Check(report, "java.var.jre_home");
        Assert.Equal(CheckState.Warning, check.State);
        Assert.Contains("JAVA_HOME isn't", check.Detail);
    }

    // --- The overall promise: Java never lights the nav badge ---

    [Fact]
    public void No_java_check_is_ever_a_problem_even_when_everything_is_wrong()
    {
        var report = Report(
            javaHome: @"C:\gone", scope: VariableScope.User, javaHomeExists: false,
            runtimePath: @"C:\jdk-8\bin\java.exe", runtimeVersion: JavaVersion.Parse("1.8.0_202"),
            installed: [Jdk(@"C:\jdk-8", "Oracle", "1.8.0_202")],
            otherVars: [new JavaVar("JRE_HOME", @"C:\jre", AgreesWithJavaHome: false)]);

        Assert.All(JavaChecks.For(report), c => Assert.NotEqual(CheckState.Problem, c.State));
    }
}
