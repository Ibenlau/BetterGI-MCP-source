using BetterGenshinImpact.GameTask.Actions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.ActionTests;

/// <summary>有人值守的开关：默认关，存得住，文件坏了当作没开</summary>
public class AiAttendanceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"BetterGI.UnitTest.{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Switch_ShouldBeOffByDefault_AndSurviveRestart()
    {
        var attendance = new AiAttendance(_path);
        Assert.False(attendance.IsAttended);

        attendance.IsAttended = true;
        Assert.True(new AiAttendance(_path).IsAttended);

        attendance.IsAttended = false;
        Assert.False(new AiAttendance(_path).IsAttended);
    }

    [Theory]
    [InlineData("{\"attended\":\"true\"}")]
    [InlineData("{\"attended\":1}")]
    [InlineData("[true]")]
    [InlineData("{坏的")]
    [InlineData("")]
    public void BadFile_ShouldCountAsOff(string text)
    {
        File.WriteAllText(_path, text);

        Assert.False(new AiAttendance(_path).IsAttended);
    }

    [Fact]
    public void SaveFailure_ShouldBeReported_AndKeepTheChoice()
    {
        Exception? reported = null;
        var attendance = new AiAttendance(Path.Combine(_path, "没有这个文件夹", "a.json"), x => reported = x) { IsAttended = true };

        Assert.True(attendance.IsAttended);
        Assert.NotNull(reported);
    }
}
