using Emuwren.Core.Cli;
using Emuwren.Core.Doctor;
using Emuwren.Core.Env;
using Emuwren.Core.Setup;

namespace Emuwren.Tests.Setup;

/// <summary>
/// The pure grouping of doctor checks into the six guided steps — tested against hand-built reports, the
/// same way <see cref="Emuwren.Tests.Doctor.DoctorJavaTests"/> tests the checks themselves.
/// </summary>
public class SetupPlanBuilderTests
{
    static DoctorReport Report(params DoctorCheck[] checks)
        => new(checks, AndroidCliLocation.Missing, AndroidCliInfo.Unknown, Env(), null);

    static EnvironmentReport Env()
        => new(null, VariableScope.NotSet, false, false, null, VariableScope.NotSet, true, null);

    static DoctorCheck Cli(CheckState state)
        => new(DoctorService.CliInstalledId, "Android CLI", state, "the cli detail");

    static DoctorCheck AndroidHome(CheckState state)
        => new(DoctorService.AndroidHomeId, "ANDROID_HOME", state, "the android home detail");

    static DoctorCheck PlatformToolsPath(CheckState state, CheckFix fix)
        => new(DoctorService.PlatformToolsId, "platform-tools on your PATH", state, "the path detail", fix);

    /// <summary>The three checks every report must carry, so a test only spells out what it's exercising.</summary>
    static DoctorCheck[] Baseline(
        CheckState cli = CheckState.Ok,
        CheckState androidHome = CheckState.Ok,
        CheckState platformToolsPath = CheckState.Ok,
        CheckFix platformToolsPathFix = CheckFix.AddPlatformToolsToPath)
        => [Cli(cli), AndroidHome(androidHome), PlatformToolsPath(platformToolsPath, platformToolsPathFix)];

    static SetupStep Step(SetupPlan plan, string id) => plan.Steps.Single(s => s.Id == id);

    // --- Fresh machine: nothing installed ---

    [Fact]
    public void With_no_cli_the_cli_step_is_the_next_thing_to_do()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(cli: CheckState.Problem, androidHome: CheckState.Problem, platformToolsPath: CheckState.Problem)),
            platformToolsInstalled: false, emulatorInstalled: false, installedImageCount: 0);

        Assert.Equal(SetupStepStatus.Todo, Step(plan, SetupPlanBuilder.CliStepId).Status);
        Assert.Equal(SetupAction.InstallCli, Step(plan, SetupPlanBuilder.CliStepId).Action);
        Assert.Equal(SetupPlanBuilder.CliStepId, plan.CurrentStepId);
    }

    [Fact]
    public void Without_the_cli_the_package_and_image_steps_are_blocked()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(cli: CheckState.Problem)),
            platformToolsInstalled: false, emulatorInstalled: false, installedImageCount: 0);

        Assert.Equal(SetupStepStatus.Blocked, Step(plan, SetupPlanBuilder.PlatformToolsStepId).Status);
        Assert.Equal(SetupStepStatus.Blocked, Step(plan, SetupPlanBuilder.SystemImageStepId).Status);
    }

    // --- CLI present, packages missing ---

    [Fact]
    public void With_the_cli_but_no_packages_the_package_step_is_next()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline()),
            platformToolsInstalled: false, emulatorInstalled: false, installedImageCount: 0);

        Assert.Equal(SetupStepStatus.Done, Step(plan, SetupPlanBuilder.CliStepId).Status);
        Assert.Equal(SetupStepStatus.Todo, Step(plan, SetupPlanBuilder.PlatformToolsStepId).Status);
        Assert.Equal(SetupAction.InstallPlatformTools, Step(plan, SetupPlanBuilder.PlatformToolsStepId).Action);
        Assert.Equal(SetupPlanBuilder.PlatformToolsStepId, plan.CurrentStepId);
    }

    [Fact]
    public void Both_packages_installed_marks_the_package_step_done_with_no_action()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline()),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 0);

        var step = Step(plan, SetupPlanBuilder.PlatformToolsStepId);
        Assert.Equal(SetupStepStatus.Done, step.Status);
        Assert.Equal(SetupAction.None, step.Action);
    }

    [Fact]
    public void One_package_missing_still_offers_the_install()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline()),
            platformToolsInstalled: true, emulatorInstalled: false, installedImageCount: 0);

        var step = Step(plan, SetupPlanBuilder.PlatformToolsStepId);
        Assert.Equal(SetupStepStatus.Todo, step.Status);
        Assert.Equal(SetupAction.InstallPlatformTools, step.Action);
    }

    // --- System-image step hides itself once an image exists ---

    [Fact]
    public void The_system_image_step_is_hidden_once_an_image_is_installed()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline()),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        Assert.Equal(SetupStepStatus.Hidden, Step(plan, SetupPlanBuilder.SystemImageStepId).Status);
        Assert.DoesNotContain(plan.Visible, s => s.Id == SetupPlanBuilder.SystemImageStepId);
    }

    [Fact]
    public void The_system_image_step_is_offered_when_none_is_installed()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline()),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 0);

        var step = Step(plan, SetupPlanBuilder.SystemImageStepId);
        Assert.Equal(SetupStepStatus.Todo, step.Status);
        Assert.Equal(SetupAction.RecommendSystemImage, step.Action);
    }

    // --- ANDROID_HOME maps the check state through ---

    [Theory]
    [InlineData(CheckState.Ok, SetupStepStatus.Done)]
    [InlineData(CheckState.Warning, SetupStepStatus.Warning)]
    [InlineData(CheckState.Problem, SetupStepStatus.Todo)]
    public void Android_home_status_follows_its_check(CheckState state, SetupStepStatus expected)
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(androidHome: state)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        var step = Step(plan, SetupPlanBuilder.AndroidHomeStepId);
        Assert.Equal(expected, step.Status);
        Assert.Equal(SetupAction.SetAndroidHome, step.Action);
    }

    [Fact]
    public void The_legacy_root_warning_is_folded_under_android_home()
    {
        var legacy = new DoctorCheck(DoctorService.LegacyRootId, "ANDROID_SDK_ROOT", CheckState.Warning, "it disagrees");
        var plan = SetupPlanBuilder.Build(
            Report(Cli(CheckState.Ok), AndroidHome(CheckState.Ok), PlatformToolsPath(CheckState.Ok, CheckFix.None), legacy),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        Assert.Contains(Step(plan, SetupPlanBuilder.AndroidHomeStepId).DetailChecks, c => c.Id == DoctorService.LegacyRootId);
    }

    [Fact]
    public void The_adb_check_is_folded_under_android_home_not_the_package_step()
    {
        // adb can't be located until ANDROID_HOME is set, so its status belongs with that step.
        var adb = new DoctorCheck(DoctorService.AdbId, "adb", CheckState.Warning, "can't tell — ANDROID_HOME isn't set");
        var plan = SetupPlanBuilder.Build(
            Report(Cli(CheckState.Ok), AndroidHome(CheckState.Problem),
                   PlatformToolsPath(CheckState.Ok, CheckFix.None), adb),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        Assert.Contains(Step(plan, SetupPlanBuilder.AndroidHomeStepId).DetailChecks, c => c.Id == DoctorService.AdbId);
        Assert.DoesNotContain(Step(plan, SetupPlanBuilder.PlatformToolsStepId).DetailChecks, c => c.Id == DoctorService.AdbId);
    }

    // --- platform-tools on PATH: add vs remove vs nothing ---

    [Fact]
    public void A_missing_path_entry_offers_to_add_it()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(platformToolsPath: CheckState.Problem, platformToolsPathFix: CheckFix.AddPlatformToolsToPath)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        var step = Step(plan, SetupPlanBuilder.PlatformToolsPathStepId);
        Assert.Equal(SetupStepStatus.Todo, step.Status);
        Assert.Equal(SetupAction.AddPlatformToolsToPath, step.Action);
    }

    [Fact]
    public void A_present_user_path_entry_offers_to_remove_it()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(platformToolsPath: CheckState.Ok, platformToolsPathFix: CheckFix.AddPlatformToolsToPath)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        var step = Step(plan, SetupPlanBuilder.PlatformToolsPathStepId);
        Assert.Equal(SetupStepStatus.Done, step.Status);
        Assert.Equal(SetupAction.RemovePlatformToolsFromPath, step.Action);
    }

    [Fact]
    public void A_machine_wide_path_entry_offers_nothing()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(platformToolsPath: CheckState.Ok, platformToolsPathFix: CheckFix.None)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        var step = Step(plan, SetupPlanBuilder.PlatformToolsPathStepId);
        Assert.Equal(SetupStepStatus.Done, step.Status);
        Assert.Equal(SetupAction.None, step.Action);
    }

    // --- Java folds its checks and never blocks ---

    [Fact]
    public void Java_warnings_fold_in_and_leave_the_step_a_warning_not_a_block()
    {
        var java = new DoctorCheck(JavaChecks.JavaHomeId, "JAVA_HOME", CheckState.Warning, "not set");
        var plan = SetupPlanBuilder.Build(
            Report(java, Cli(CheckState.Ok), AndroidHome(CheckState.Ok), PlatformToolsPath(CheckState.Ok, CheckFix.None)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        var step = Step(plan, SetupPlanBuilder.JavaStepId);
        Assert.Equal(SetupStepStatus.Warning, step.Status);
        Assert.Equal(SetupAction.None, step.Action);
        Assert.Contains(step.DetailChecks, c => c.Id == JavaChecks.JavaHomeId);
    }

    [Fact]
    public void All_ok_java_checks_leave_the_step_done()
    {
        var java = new DoctorCheck(JavaChecks.JavaHomeId, "JAVA_HOME", CheckState.Ok, "set");
        var plan = SetupPlanBuilder.Build(
            Report(java, Cli(CheckState.Ok), AndroidHome(CheckState.Ok), PlatformToolsPath(CheckState.Ok, CheckFix.None)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 1);

        Assert.Equal(SetupStepStatus.Done, Step(plan, SetupPlanBuilder.JavaStepId).Status);
    }

    // --- Whole-plan sanity ---

    [Fact]
    public void A_fully_set_up_machine_is_all_clear()
    {
        var plan = SetupPlanBuilder.Build(
            Report(Baseline(platformToolsPathFix: CheckFix.None)),
            platformToolsInstalled: true, emulatorInstalled: true, installedImageCount: 2);

        Assert.True(plan.AllClear);
        Assert.Equal(0, plan.OutstandingCount);
        Assert.Null(plan.CurrentStepId);
    }
}
