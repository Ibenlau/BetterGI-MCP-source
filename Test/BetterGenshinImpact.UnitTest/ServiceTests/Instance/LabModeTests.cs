using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Instance;

/// <summary>
/// 开发隔离模式：默认必须与上游完全一致，只有明确开启才使用单独的系统级名称
/// </summary>
public class LabModeTests
{
    private const string UserSid = "S-1-5-21-1000-2000-3000-4000";

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(false, "", false)]
    [InlineData(false, "0", false)]
    [InlineData(false, "1", true)]
    [InlineData(true, null, true)]
    [InlineData(true, "0", true)]
    public void Resolve_ShouldEnableOnlyWhenRequested(bool hasArgument, string? environmentValue, bool expected)
    {
        Assert.Equal(expected, LabMode.Resolve(hasArgument, environmentValue));
    }

    [Fact]
    public void SystemNames_ShouldMatchUpstreamByDefault()
    {
        Assert.Equal($"BetterGI.v2.user-{UserSid}.root", InstancePipeNames.ForUserSid(UserSid, isLabMode: false));
        Assert.Equal($"BetterGI.v2.user-{UserSid}.control", InstancePipeNames.ControlForUserSid(UserSid, isLabMode: false));
        Assert.StartsWith(@"Local\BetterGI.WebView.", WebViewInstanceStore.MutexName("a", isLabMode: false));
        Assert.Equal("BetterGI/ChildSession", ChildSessionCredentialStore.CredentialTargetName(isLabMode: false));
    }

    [Fact]
    public void SystemNames_ShouldBeSeparateInLabMode()
    {
        Assert.Equal($"BetterGI.Lab.v2.user-{UserSid}.root", InstancePipeNames.ForUserSid(UserSid, isLabMode: true));
        Assert.Equal($"BetterGI.Lab.v2.user-{UserSid}.control", InstancePipeNames.ControlForUserSid(UserSid, isLabMode: true));
        Assert.StartsWith(@"Local\BetterGI.Lab.WebView.", WebViewInstanceStore.MutexName("a", isLabMode: true));
        Assert.Equal("BetterGI.Lab/ChildSession", ChildSessionCredentialStore.CredentialTargetName(isLabMode: true));
    }

    [Fact]
    public void Parse_ShouldNotEnableLabModeByDefault()
    {
        Assert.False(CommandLineOptions.Parse(["BetterGI.exe"]).IsLabMode);
        Assert.False(CommandLineOptions.Parse(["BetterGI.exe", "--startGroups", "每日"]).IsLabMode);
    }

    [Theory]
    [InlineData("--lab", "--startGroups", "每日")]
    [InlineData("--startGroups", "每日", "--lab")]
    public void Parse_ShouldKeepTaskArgumentsWithLabMode(params string[] arguments)
    {
        var options = CommandLineOptions.Parse(["BetterGI.exe", .. arguments]);

        Assert.True(options.IsLabMode);
        Assert.Equal(CommandLineAction.StartGroups, options.Action);
        Assert.Equal(["每日"], options.GroupNames);
    }

    [Fact]
    public void AppendTo_ShouldPassLabModeOnceAndOnlyWhenEnabled()
    {
        var arguments = new List<string> { "start" };

        LabMode.AppendTo(arguments, isLabMode: false);
        Assert.Equal(["start"], arguments);

        LabMode.AppendTo(arguments, isLabMode: true);
        LabMode.AppendTo(arguments, isLabMode: true);
        Assert.Equal(["start", "--lab"], arguments);
    }
}
