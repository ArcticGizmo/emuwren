using Emuwren.Core.Env;

namespace Emuwren.Tests.Env;

public class EnvironmentServiceTests
{
    const string Sdk = @"C:\Users\jo\AppData\Local\Android\Sdk";
    const string Entry = @"%ANDROID_HOME%\platform-tools";

    static (EnvironmentService Service, FakeEnvironmentEditor Editor, FakeFileProbe Probe) Build(
        string? androidHome = Sdk,
        string? rawPath = @"C:\a",
        bool sdkOnDisk = true)
    {
        var editor = new FakeEnvironmentEditor().WithPath(rawPath);
        if (androidHome is not null) editor.WithVariable(EnvironmentService.AndroidHomeVar, androidHome);

        var probe = new FakeFileProbe();
        if (sdkOnDisk) probe.WithDirectory(Path.Combine(Sdk, "platform-tools"), Path.Combine(Sdk, "platforms"));

        return (new EnvironmentService(editor, probe), editor, probe);
    }

    // --- Read ---

    [Fact]
    public void Read_reports_a_healthy_setup()
    {
        var (service, _, _) = Build(rawPath: $@"C:\a;{Entry}");

        var report = service.Read();

        Assert.Equal(Sdk, report.AndroidHome);
        Assert.Equal(VariableScope.User, report.AndroidHomeScope);
        Assert.True(report.AndroidHomeExists);
        Assert.True(report.AndroidHomeLooksLikeSdk);
        Assert.True(report.AndroidHomeUsable);
        Assert.Equal(VariableScope.User, report.PlatformToolsScope);
        Assert.True(report.PlatformToolsOnPath);
        Assert.True(report.PathReadable);
    }

    // --- Machine scope. This is what a real machine looked like: ANDROID_HOME set in HKLM by an
    // Android Studio install, with nothing at all at user scope. A service that only read HKCU reported
    // "not set" while every other tool on the machine saw it fine.

    [Fact]
    public void A_machine_wide_android_home_is_reported_as_set_not_missing()
    {
        var editor = new FakeEnvironmentEditor().WithPath(@"C:\a")
            .WithMachineVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var service = new EnvironmentService(editor, SdkProbe());

        var report = service.Read();

        Assert.Equal(Sdk, report.AndroidHome);
        Assert.Equal(VariableScope.Machine, report.AndroidHomeScope);
        Assert.True(report.AndroidHomeIsMachineWide);
        Assert.True(report.AndroidHomeUsable);
    }

    [Fact]
    public void A_user_scope_value_shadows_the_machine_one()
    {
        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithMachineVariable(EnvironmentService.AndroidHomeVar, @"D:\machine\sdk")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var service = new EnvironmentService(editor, SdkProbe());

        var report = service.Read();

        Assert.Equal(Sdk, report.AndroidHome);
        Assert.Equal(VariableScope.User, report.AndroidHomeScope);
        Assert.False(report.AndroidHomeIsMachineWide);
    }

    [Fact]
    public void Platform_tools_on_the_machine_path_counts_as_present()
    {
        // Otherwise Emuwren would offer to add a user-scope duplicate of an entry that already works.
        var editor = new FakeEnvironmentEditor()
            .WithPath(@"C:\a")
            .WithMachinePath($@"C:\windows;{Sdk}\platform-tools")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var service = new EnvironmentService(editor, SdkProbe());

        var report = service.Read();

        Assert.Equal(VariableScope.Machine, report.PlatformToolsScope);
        Assert.True(report.PlatformToolsOnPath);
        Assert.True(report.PlatformToolsIsMachineWide);
    }

    [Fact]
    public void The_user_path_wins_when_the_entry_is_at_both_scopes()
    {
        var editor = new FakeEnvironmentEditor()
            .WithPath($@"C:\a;{Entry}")
            .WithMachinePath($@"{Sdk}\platform-tools")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var service = new EnvironmentService(editor, SdkProbe());

        // User scope is the one Emuwren can actually edit, so it's the one reported.
        Assert.Equal(VariableScope.User, service.Read().PlatformToolsScope);
    }

    static FakeFileProbe SdkProbe()
        => new FakeFileProbe().WithDirectory(Path.Combine(Sdk, "platform-tools"), Path.Combine(Sdk, "platforms"));

    [Fact]
    public void Read_reports_an_unset_android_home()
    {
        var (service, _, _) = Build(androidHome: null);

        var report = service.Read();

        Assert.Null(report.AndroidHome);
        Assert.Equal(VariableScope.NotSet, report.AndroidHomeScope);
        Assert.False(report.AndroidHomeUsable);
    }

    [Fact]
    public void Read_distinguishes_a_missing_directory_from_a_wrong_one()
    {
        var (missing, _, _) = Build(sdkOnDisk: false);
        Assert.False(missing.Read().AndroidHomeExists);

        // Exists, but has none of the markers — a plausible mistake (pointing at the parent folder).
        var editor = new FakeEnvironmentEditor().WithPath("").WithVariable(EnvironmentService.AndroidHomeVar, Sdk);
        var wrong = new EnvironmentService(editor, new FakeFileProbe().WithDirectory(Sdk));

        var report = wrong.Read();
        Assert.True(report.AndroidHomeExists);
        Assert.False(report.AndroidHomeLooksLikeSdk);
    }

    [Fact]
    public void Read_sees_platform_tools_written_out_in_full()
    {
        // How this machine actually looks: the expanded path, not the variable.
        var (service, _, _) = Build(rawPath: $@"C:\a;{Sdk}\platform-tools");

        Assert.True(service.Read().PlatformToolsOnPath);
    }

    [Fact]
    public void An_unreadable_path_is_reported_rather_than_treated_as_empty()
    {
        var (service, _, _) = Build(rawPath: null);

        var report = service.Read();

        Assert.False(report.PathReadable);
        Assert.False(report.PlatformToolsOnPath);
        Assert.Equal(VariableScope.NotSet, report.PlatformToolsScope);
    }

    // --- The legacy variable ---

    [Fact]
    public void A_disagreeing_legacy_sdk_root_is_flagged()
    {
        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk)
            .WithVariable(EnvironmentService.LegacySdkRootVar, @"D:\other\sdk");
        var service = new EnvironmentService(editor, new FakeFileProbe().WithDirectory(Sdk));

        Assert.True(service.Read().LegacyDisagrees);
    }

    [Fact]
    public void A_legacy_sdk_root_that_agrees_is_not_flagged()
    {
        var editor = new FakeEnvironmentEditor().WithPath("")
            .WithVariable(EnvironmentService.AndroidHomeVar, Sdk)
            // Same directory, spelt with a trailing slash — not a disagreement.
            .WithVariable(EnvironmentService.LegacySdkRootVar, Sdk + @"\");
        var service = new EnvironmentService(editor, new FakeFileProbe().WithDirectory(Sdk));

        Assert.False(service.Read().LegacyDisagrees);
    }

    // --- Setting ANDROID_HOME ---

    [Fact]
    public void SetAndroidHome_writes_the_variable()
    {
        var (service, editor, _) = Build(androidHome: null);
        new FakeFileProbe();

        service.SetAndroidHome(Sdk);

        Assert.Equal(Sdk, editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
    }

    [Fact]
    public void SetAndroidHome_trims_a_trailing_separator()
    {
        var (service, editor, _) = Build(androidHome: null);

        service.SetAndroidHome(Sdk + @"\");

        Assert.Equal(Sdk, editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
    }

    [Fact]
    public void SetAndroidHome_refuses_a_directory_that_isnt_there()
    {
        // Better to leave it unset than to point it at a typo: everything downstream then fails
        // confusingly instead of saying "not configured".
        var (service, editor, _) = Build(androidHome: null, sdkOnDisk: false);

        var ex = Assert.Throws<ArgumentException>(() => service.SetAndroidHome(@"C:\nope"));

        Assert.Contains("doesn't exist", ex.Message);
        Assert.Null(editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
    }

    [Fact]
    public void SetAndroidHome_allows_a_missing_directory_when_asked_explicitly()
    {
        var (service, editor, _) = Build(androidHome: null, sdkOnDisk: false);

        service.SetAndroidHome(@"C:\future\sdk", allowMissing: true);

        Assert.Equal(@"C:\future\sdk", editor.GetUserVariable(EnvironmentService.AndroidHomeVar));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SetAndroidHome_refuses_a_blank_path(string path)
    {
        var (service, _, _) = Build(androidHome: null);

        Assert.Throws<ArgumentException>(() => service.SetAndroidHome(path));
    }

    // --- PATH editing ---

    [Fact]
    public void AddPlatformToolsToPath_appends_the_unexpanded_entry()
    {
        var (service, editor, _) = Build(rawPath: @"C:\a");

        var change = service.AddPlatformToolsToPath();

        Assert.True(change.Changes);
        Assert.Equal($@"C:\a;{Entry}", editor.RawPath);
        Assert.Equal(1, editor.PathWrites);
    }

    [Fact]
    public void Adding_when_already_present_writes_nothing_at_all()
    {
        var (service, editor, _) = Build(rawPath: $@"C:\a;{Entry}");

        var change = service.AddPlatformToolsToPath();

        Assert.False(change.Changes);
        Assert.Equal(0, editor.PathWrites);
    }

    [Fact]
    public void Adding_when_the_expanded_form_is_present_writes_nothing()
    {
        var (service, editor, _) = Build(rawPath: $@"C:\a;{Sdk}\platform-tools");

        Assert.False(service.AddPlatformToolsToPath().Changes);
        Assert.Equal(0, editor.PathWrites);
    }

    [Fact]
    public void RemovePlatformToolsFromPath_takes_out_both_spellings()
    {
        var (service, editor, _) = Build(rawPath: $@"C:\a;{Entry};C:\b;{Sdk}\platform-tools");

        service.RemovePlatformToolsFromPath();

        Assert.Equal(@"C:\a;C:\b", editor.RawPath);
    }

    [Fact]
    public void A_preview_shows_the_change_without_making_it()
    {
        var (service, editor, _) = Build(rawPath: @"C:\a");

        var preview = service.PreviewAddPlatformTools();

        Assert.Equal(@"C:\a", preview.Before);
        Assert.Equal($@"C:\a;{Entry}", preview.After);
        Assert.Equal(0, editor.PathWrites);
        Assert.Equal(@"C:\a", editor.RawPath);
    }

    [Fact]
    public void An_unreadable_path_is_never_written_over()
    {
        // The failure that would matter most: treating "couldn't read" as "empty" would replace the
        // user's entire PATH with one entry.
        var (service, editor, _) = Build(rawPath: null);

        Assert.Throws<InvalidOperationException>(() => service.AddPlatformToolsToPath());
        Assert.Equal(0, editor.PathWrites);
        Assert.Null(editor.RawPath);
    }

    [Fact]
    public void Other_variable_entries_are_left_unexpanded_by_a_write()
    {
        var (service, editor, _) = Build(rawPath: @"%JAVA_HOME%\bin;C:\a");

        service.AddPlatformToolsToPath();

        Assert.StartsWith(@"%JAVA_HOME%\bin;", editor.RawPath);
    }

    [Fact]
    public void LooksLikeSdk_accepts_any_single_marker()
    {
        var probe = new FakeFileProbe().WithDirectory(@"C:\sdk\emulator");
        var service = new EnvironmentService(new FakeEnvironmentEditor(), probe);

        Assert.True(service.LooksLikeSdk(@"C:\sdk"));
        Assert.False(service.LooksLikeSdk(@"C:\elsewhere"));
    }
}
