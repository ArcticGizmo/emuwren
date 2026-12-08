using Emuwren.Core.Processes;

namespace Emuwren.Tests.Processes;

public class ProcessRunnerTests
{
    static readonly string Cmd = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";

    [Fact]
    public void Captures_stdout_and_a_zero_exit()
    {
        var result = new ProcessRunner().Run(Cmd, ["/c", "echo", "hello"]);

        Assert.Equal(0, result.ExitCode);
        Assert.True(result.Success);
        Assert.Contains("hello", result.StdOut);
    }

    [Fact]
    public void Captures_a_non_zero_exit()
    {
        var result = new ProcessRunner().Run(Cmd, ["/c", "exit", "3"]);

        Assert.Equal(3, result.ExitCode);
        Assert.False(result.Success);
    }

    [Fact]
    public void Streams_each_line_to_the_sink_as_it_arrives()
    {
        var lines = new List<string>();

        new ProcessRunner().Run(Cmd, ["/c", "echo one && echo two"], onOutput: lines.Add);

        Assert.Contains("one", string.Join('\n', lines));
        Assert.Contains("two", string.Join('\n', lines));
    }

    [Fact]
    public void An_empty_environment_value_removes_the_variable_from_the_child()
    {
        // A variable cleared since launch must not leak through from this process's frozen block.
        var name = "EMUWREN_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, "inherited");
        try
        {
            var inherited = new ProcessRunner().Run(Cmd, ["/c", "set", name]);
            var removed = new ProcessRunner().Run(Cmd, ["/c", "set", name],
                environment: new Dictionary<string, string> { [name] = "" });
            var replaced = new ProcessRunner().Run(Cmd, ["/c", "set", name],
                environment: new Dictionary<string, string> { [name] = "given" });

            Assert.Contains("inherited", inherited.StdOut);
            Assert.DoesNotContain(name, removed.StdOut, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("given", replaced.StdOut);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public void A_missing_executable_throws_a_legible_ProcessException()
    {
        var ex = Assert.Throws<ProcessException>(() =>
            new ProcessRunner().Run("emuwren-no-such-tool.exe", []));

        Assert.Contains("could not start", ex.Message);
    }

    [Fact]
    public void EnsureSuccess_throws_with_the_command_line_and_stderr()
    {
        var result = new ProcessResult("tool.exe", ["--flag", "value"], 1, "", "it went wrong");

        var ex = Assert.Throws<ProcessException>(result.EnsureSuccess);

        Assert.Contains("tool.exe --flag value", ex.Message);
        Assert.Contains("it went wrong", ex.Message);
    }

    [Fact]
    public void OutLines_splits_and_drops_carriage_returns_and_blanks()
    {
        var result = new ProcessResult("x", [], 0, "one\r\n\r\ntwo\r\n", "");

        Assert.Equal(["one", "two"], result.OutLines);
    }
}
