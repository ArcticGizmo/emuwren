using Emuwren.Core.Env;
using Emuwren.Core.Java;
using Emuwren.Core.Processes;

namespace Emuwren.Tests.Java;

public class JavaServiceTests
{
    const string Adoptium17 = @"C:\Program Files\Eclipse Adoptium\jdk-17.0.9";
    const string Microsoft21 = @"C:\Program Files\Microsoft\jdk-21.0.1";
    const string Jbr = @"C:\Program Files\Android\Android Studio\jbr";

    static string Release(string vendor, string version) =>
        $"IMPLEMENTOR=\"{vendor}\"\nJAVA_VERSION=\"{version}\"\nOS_NAME=\"Windows\"";

    /// <summary>Register a JDK home in the probe: its <c>bin\java.exe</c> and its <c>release</c> file.</summary>
    static void AddJdk(FakeFileProbe probe, string home, string vendor, string version)
    {
        probe.WithFile(Path.Combine(home, "bin", "java.exe"));
        probe.WithFileText(Path.Combine(home, "release"), Release(vendor, version));
    }

    static JavaService Service(
        FakeEnvironmentEditor editor, FakeFileProbe probe, JavaSearchContext context,
        RecordingProcessRunner? runner = null)
        => new(editor, probe, runner ?? new RecordingProcessRunner(), () => context);

    // --- Discovery ---

    [Fact]
    public void Discovers_jdks_under_the_scan_parents_newest_first()
    {
        var probe = new FakeFileProbe();
        AddJdk(probe, Adoptium17, "Eclipse Adoptium", "17.0.9");
        AddJdk(probe, Microsoft21, "Microsoft", "21.0.1");
        var context = new JavaSearchContext(
            PathDirectories: [],
            ScanParents: [@"C:\Program Files\Eclipse Adoptium", @"C:\Program Files\Microsoft"],
            DirectHomes: []);

        var report = Service(new FakeEnvironmentEditor(), probe, context).Read();

        Assert.Collection(report.Installed,
            j => Assert.Equal(Microsoft21, j.Path),   // 21 sorts before 17
            j => Assert.Equal(Adoptium17, j.Path));
        Assert.Equal("Microsoft 21.0.1", report.Installed[0].Label);
        Assert.Equal("Eclipse Temurin 17.0.9", report.Installed[1].Label);
    }

    [Fact]
    public void Finds_a_bundled_runtime_at_a_direct_home()
    {
        var probe = new FakeFileProbe();
        AddJdk(probe, Jbr, "JetBrains s.r.o.", "17.0.6");
        var context = new JavaSearchContext([], [], [Jbr]);

        var report = Service(new FakeEnvironmentEditor(), probe, context).Read();

        var found = Assert.Single(report.Installed);
        Assert.Equal(Jbr, found.Path);
        Assert.Equal("JetBrains Runtime", found.Vendor);
    }

    [Fact]
    public void A_folder_without_java_exe_is_not_counted_as_a_jdk()
    {
        // A stray directory under a scan parent that isn't actually a JDK.
        var probe = new FakeFileProbe().WithDirectory(@"C:\Program Files\Java\stray");
        var context = new JavaSearchContext([], [@"C:\Program Files\Java"], []);

        Assert.Empty(Service(new FakeEnvironmentEditor(), probe, context).Read().Installed);
    }

    // --- JAVA_HOME ---

    [Fact]
    public void Reads_java_home_with_its_version_and_scope()
    {
        var probe = new FakeFileProbe();
        AddJdk(probe, Adoptium17, "Eclipse Adoptium", "17.0.9");
        var editor = new FakeEnvironmentEditor().WithVariable(JavaService.JavaHomeVar, Adoptium17);

        var report = Service(editor, probe, new JavaSearchContext([], [], [])).Read();

        Assert.Equal(Adoptium17, report.JavaHome);
        Assert.Equal(VariableScope.User, report.JavaHomeScope);
        Assert.True(report.JavaHomeExists);
        Assert.True(report.JavaHomeIsJdk);
        Assert.Equal(17, report.JavaHomeVersion!.Feature);
        // JAVA_HOME's own directory is a JDK we know about, so it appears in the installed list too.
        Assert.Contains(report.Installed, j => j.Path == Adoptium17);
    }

    [Fact]
    public void A_machine_wide_java_home_is_reported_as_such()
    {
        var probe = new FakeFileProbe();
        AddJdk(probe, Adoptium17, "Eclipse Adoptium", "17.0.9");
        var editor = new FakeEnvironmentEditor().WithMachineVariable(JavaService.JavaHomeVar, Adoptium17);

        var report = Service(editor, probe, new JavaSearchContext([], [], [])).Read();

        Assert.Equal(VariableScope.Machine, report.JavaHomeScope);
        Assert.True(report.JavaHomeIsMachineWide);
    }

    [Fact]
    public void Java_home_pointing_at_a_non_jdk_folder_is_not_a_jdk()
    {
        var probe = new FakeFileProbe().WithDirectory(@"C:\wrong");
        var editor = new FakeEnvironmentEditor().WithVariable(JavaService.JavaHomeVar, @"C:\wrong");

        var report = Service(editor, probe, new JavaSearchContext([], [], [])).Read();

        Assert.True(report.JavaHomeExists);
        Assert.False(report.JavaHomeIsJdk);
        Assert.Null(report.JavaHomeVersion);
    }

    // --- The PATH runtime ---

    [Fact]
    public void Resolves_the_path_java_and_reads_its_version_from_disk_without_spawning()
    {
        var probe = new FakeFileProbe();
        AddJdk(probe, Adoptium17, "Eclipse Adoptium", "17.0.9");
        var runner = new RecordingProcessRunner();
        var context = new JavaSearchContext([Path.Combine(Adoptium17, "bin")], [], []);

        var report = Service(new FakeEnvironmentEditor(), probe, context, runner).Read();

        Assert.Equal(Path.Combine(Adoptium17, "bin", "java.exe"), report.RuntimePath);
        Assert.Equal(17, report.RuntimeVersion!.Feature);
        Assert.Empty(runner.Calls);   // read from the release file — the JVM was never launched
    }

    [Fact]
    public void A_shim_with_no_release_file_falls_back_to_asking_the_jvm()
    {
        const string shim = @"C:\Program Files\Common Files\Oracle\Java\javapath";
        var probe = new FakeFileProbe().WithFile(Path.Combine(shim, "java.exe"));   // no release file beside it
        var runner = new RecordingProcessRunner().Responds((_, args) => args.Contains("-version")
            ? new ProcessResult("", args, 0, "", "openjdk version \"21\" 2023-09-19\nOpenJDK Runtime Environment Temurin-21+35")
            : null);
        var context = new JavaSearchContext([shim], [], []);

        var report = Service(new FakeEnvironmentEditor(), probe, context, runner).Read();

        Assert.Equal(Path.Combine(shim, "java.exe"), report.RuntimePath);
        Assert.Equal(21, report.RuntimeVersion!.Feature);
        Assert.Contains(runner.Calls, c => c.ArgLine.Contains("-version"));
    }

    // --- Other java variables ---

    [Fact]
    public void Surfaces_jdk_home_and_jre_home_and_whether_they_agree()
    {
        var probe = new FakeFileProbe();
        AddJdk(probe, Adoptium17, "Eclipse Adoptium", "17.0.9");
        var editor = new FakeEnvironmentEditor()
            .WithVariable(JavaService.JavaHomeVar, Adoptium17)
            .WithVariable(JavaService.JdkHomeVar, Adoptium17 + @"\")   // same place, trailing slash
            .WithVariable(JavaService.JreHomeVar, @"C:\other\jre");

        var report = Service(editor, probe, new JavaSearchContext([], [], [])).Read();

        Assert.True(Assert.Single(report.OtherVars, v => v.Name == JavaService.JdkHomeVar).AgreesWithJavaHome);
        Assert.False(Assert.Single(report.OtherVars, v => v.Name == JavaService.JreHomeVar).AgreesWithJavaHome);
    }

    [Fact]
    public void An_unset_other_variable_produces_no_entry()
    {
        var report = Service(new FakeEnvironmentEditor(), new FakeFileProbe(), new JavaSearchContext([], [], [])).Read();

        Assert.Empty(report.OtherVars);
    }

    // --- Nothing installed ---

    [Fact]
    public void An_empty_machine_reports_nothing_set()
    {
        var report = Service(new FakeEnvironmentEditor(), new FakeFileProbe(), new JavaSearchContext([], [], [])).Read();

        Assert.False(report.JavaHomeSet);
        Assert.False(report.RuntimeOnPath);
        Assert.Empty(report.Installed);
    }
}
