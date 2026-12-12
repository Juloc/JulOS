using System.Diagnostics;

namespace JulOS.Tests.Hosts;

/// <summary>The installer in a dry run (it changes nothing): a desktop machine gets both agents, the session agent starts with --role desktop, the permission words belong to the system service, and a code that does not say which agent it is for is refused when two are installed (decision 93).</summary>
public class AgentInstallerTests
{
    private static (int Code, string Text) Run(bool desktop, params string[] args)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "JulOS", "AgentFiles"))) dir = dir.Parent;
        var script = Path.Combine(dir!.FullName, "src", "JulOS", "AgentFiles", "install-agent.sh");
        var home = Directory.CreateTempSubdirectory("julos-install-home-");
        try
        {
            ProcessStartInfo start = new("sh") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(script);
            foreach (var a in new[] { "--dry-run", "--server", "https://julos.example.org" }.Concat(args)) start.ArgumentList.Add(a);
            start.Environment["JULOS_INSTALL_FAKE_DESKTOP"] = desktop ? "1" : "0";
            start.Environment["JULOS_INSTALL_FAKE_HOME"] = home.FullName;
            using var p = Process.Start(start)!;
            var text = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(30_000));
            return (p.ExitCode, text.Result + err.Result);
        }
        finally { home.Delete(true); }
    }

    private const string HostCode = "ABCDE-FGHIJ", DesktopCode = "KLMNO-PQRST";

    [Fact]
    public void A_desktop_machine_gets_the_system_service_first_and_the_session_agent_with_its_role()
    {
        var (code, text) = Run(true, "--code-host", HostCode, "--code-desktop", DesktopCode);
        Assert.Equal(0, code);
        Assert.Contains("the system service (role host) and the session agent", text);
        Assert.True(text.IndexOf("JulOS system service (role host)", StringComparison.Ordinal) < text.IndexOf("JulOS session agent (role desktop)", StringComparison.Ordinal));
        Assert.Contains("--desktop --role desktop", text);
        Assert.Contains("--role host", text);
        Assert.DoesNotContain("one machine, one agent", text);
    }

    [Fact]
    public void A_machine_without_a_desktop_gets_only_the_system_service_and_the_desktop_code_is_not_used()
    {
        var (code, text) = Run(false, "--code-host", HostCode, "--code-desktop", DesktopCode);
        Assert.Equal(0, code);
        Assert.DoesNotContain("session agent (role desktop)", text);
        Assert.Contains("--code-desktop is not used", text);
    }

    [Fact]
    public void The_one_time_code_goes_to_the_enrol_child_through_stdin_and_never_on_its_command_line()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "JulOS", "AgentFiles"))) dir = dir.Parent;
        var script = File.ReadAllText(Path.Combine(dir!.FullName, "src", "JulOS", "AgentFiles", "install-agent.sh"));
        Assert.Contains("--code-stdin", script);
        Assert.DoesNotContain("--code \"$ROLE_CODE\"", script);
        Assert.DoesNotContain("--code \"$CODE", script);
    }

    [Fact]
    public void The_permission_words_belong_to_the_system_service_only_and_a_plain_code_is_refused_for_two_agents()
    {
        var (code, text) = Run(true, "--desktop", "--code", DesktopCode, "--allow", "reboot");
        Assert.Equal(0, code);
        Assert.Contains("--allow is not used", text);
        Assert.DoesNotContain("permissions", text);          // no permission file and no helper for the session agent alone
        var (refused, why) = Run(true, "--code", HostCode);
        Assert.NotEqual(0, refused);
        Assert.Contains("give --code-host and --code-desktop", why);
    }
}
