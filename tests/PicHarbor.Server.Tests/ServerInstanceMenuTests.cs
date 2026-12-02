using PicHarbor.Server.Runtime;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class ServerInstanceMenuTests
{
    private static PidRecord SampleRecord() => new(
        Pid: 4242,
        Url: "http://127.0.0.1:18492",
        StartedAtUtc: DateTimeOffset.UtcNow,
        Version: "2.8.0",
        Port: 18492,
        BindMode: "local",
        DataDir: @"C:\Temp\ph-data",
        SilentMode: true,
        ExecutablePath: @"C:\App\PicHarbor.Server.exe",
        LaunchArgs: ["--silent", "--port", "18492", "--data-dir", @"C:\Temp\ph-data"]);

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    public void Menu_Option1OrEnter_OpensManagementPage(string inputLine)
    {
        string? opened = null;
        var output = new StringWriter();
        int code = ServerInstanceMenu.RunInteractive(
            SampleRecord(),
            @"C:\Temp\ph-data",
            input: new StringReader(inputLine + "\n"),
            output: output,
            openBrowser: url => opened = url);

        Assert.Equal(0, code);
        Assert.Equal("http://127.0.0.1:18492", opened);
        Assert.Contains("4242", output.ToString());
    }

    [Fact]
    public void Menu_InvalidThenOption2_RepromptsAndRestarts()
    {
        bool restarted = false;
        var output = new StringWriter();
        int code = ServerInstanceMenu.RunInteractive(
            SampleRecord(),
            @"C:\Temp\ph-data",
            input: new StringReader("invalid\n9\n2\n"),
            output: output,
            restartAction: (_, _, _, _) =>
            {
                restarted = true;
                return (true, SampleRecord() with { Pid = 9999 }, "PicHarbor.Server restarted (PID 9999).");
            });

        Assert.Equal(0, code);
        Assert.True(restarted);
        Assert.Contains("无效选项", output.ToString());
        Assert.Contains("9999", output.ToString());
    }

    [Fact]
    public void Menu_Option3_StopsRunningInstance()
    {
        bool stopped = false;
        var output = new StringWriter();
        int code = ServerInstanceMenu.RunInteractive(
            SampleRecord(),
            @"C:\Temp\ph-data",
            input: new StringReader("3\n"),
            output: output,
            stopAction: _ => { stopped = true; return true; });

        Assert.Equal(0, code);
        Assert.True(stopped);
        Assert.Contains("已停止", output.ToString());
    }

    [Theory]
    [InlineData("4\n")]
    [InlineData("")] // EOF
    public void Menu_Option4OrEof_ExitsWithoutAction(string rawInput)
    {
        bool anyAction = false;
        var output = new StringWriter();
        using var reader = rawInput.Length == 0 ? new StringReader("") : new StringReader(rawInput);
        int code = ServerInstanceMenu.RunInteractive(
            SampleRecord(),
            @"C:\Temp\ph-data",
            input: reader,
            output: output,
            openBrowser: _ => anyAction = true,
            restartAction: (_, _, _, _) => { anyAction = true; return (true, null, ""); },
            stopAction: _ => { anyAction = true; return true; });

        Assert.Equal(0, code);
        Assert.False(anyAction);
    }

    [Fact]
    public void CliOptions_ParsesRestartAndBuildsPreservedLaunchArgs()
    {
        ServerCliOptions cli = ServerCliOptions.Parse(["--restart", "--data-dir", @"C:\Temp\ph-data"]);
        Assert.True(cli.RestartRequested);
        Assert.Equal(@"C:\Temp\ph-data", cli.DataDirOverride);

        IReadOnlyList<string> args = ServerLaunchManager.BuildRestartLaunchArgs(SampleRecord(), @"C:\Temp\ph-data");
        Assert.Contains("--port", args);
        Assert.Contains("18492", args);
        Assert.Contains("--data-dir", args);
        Assert.Contains(@"C:\Temp\ph-data", args);
        Assert.Contains("--silent", args);
        Assert.Contains("--daemon-child", args);
        Assert.DoesNotContain("--restart", args);
        Assert.DoesNotContain("--autostart", args);
    }
}
