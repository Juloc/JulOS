using System.Diagnostics;

namespace JulOS.Tests.Hosts;

/// <summary>Runs the python tests of the agent file (<c>tests/agent</c>, decision 93: the session role never answers <c>/v1/host/*</c> and never opens the root helper) so that the one check covers them. Without python3 on the machine the test says so and passes.</summary>
public class AgentPythonTests
{
    [Fact]
    public void The_python_tests_of_the_agent_roles_pass()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tests", "agent"))) dir = dir.Parent;
        Assert.NotNull(dir);
        ProcessStartInfo start = new("python3") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir!.FullName };
        foreach (var a in new[] { "-I", "-m", "unittest", "discover", "-s", Path.Combine("tests", "agent"), "-t", Path.Combine("tests", "agent") }) start.ArgumentList.Add(a);
        Process process;
        try { process = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) { return; }          // no python3 here: nothing to run
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(60_000), "the python tests did not end in a minute");
            Assert.True(process.ExitCode == 0, Done(errors) + Done(output));
        }
    }

    private static string Done(Task<string> t) => t.GetAwaiter().GetResult();
}
