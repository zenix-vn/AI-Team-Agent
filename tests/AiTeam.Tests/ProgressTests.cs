using AiTeam.Core;
using Xunit;

public class ProgressTests
{
    [Theory]
    [InlineData(StepState.Completed)]
    [InlineData(StepState.Failed)]
    [InlineData(StepState.Canceled)]
    public async Task Always_reports_end(StepState state)
    {
        var calls = new List<StepProgress>();
        var fake = new Fake((_, _) => state switch
        {
            StepState.Failed => throw new IOException(),
            StepState.Canceled => throw new OperationCanceledException(),
            _ => new(true, "ok", null, null) { Usage = new(1, 0, 0, 0.25) }
        });
        var team = new TeamRunner(fake, (_, _) => { }, (_, _) => { }, calls.Add);
        var run = team.RunAsync("test", Workspace.Direct(Path.GetTempPath()),
            new(TeamMode.Single, AgentKind.Codex, [AgentKind.Codex], 0, new Dictionary<AgentKind, string>(), Level.Easy), default);
        if (state == StepState.Completed) Assert.Equal(0.25, (await run).EstimatedUsd);
        else if (state == StepState.Canceled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else await Assert.ThrowsAsync<IOException>(() => run);
        Assert.Equal(new[] { StepState.Running, state }, calls.Select(c => c.State));
        Assert.Equal(calls[0].Id, calls[1].Id);
    }

    [Fact] public void Catalog_defaults_and_validation()
    {
        var c = ModelCatalog.FromJson("""{"Staff":[{"Id":"boss"},{"Id":"dev","CanWrite":true,"Backup":null}]}""");
        Assert.All(c.Staff, s => Assert.Empty(s.Backup));
        foreach (var json in new[] { """{"Staff":null}""", """{"Models":null}""", """{"Staff":[{}]}""",
            """{"Staff":[{"Id":"a","CanWrite":true}]}""", """{"Staff":[{"Id":"a"},{"Id":"A","CanWrite":true}]}""" })
            Assert.Throws<System.Text.Json.JsonException>(() => ModelCatalog.FromJson(json));
    }

    [Fact] public void Live_text_is_readable()
    {
        Assert.Equal("Chạy: \"git status\"", LiveText.Tool("command_execution \"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -Command \"git status\""));
        Assert.Equal("Read a.cs", LiveText.Tool("Read a.cs"));
        var t = LiveText.Message("""{"decision":"fix","reason":"sai","staff":"dev","brief":"một\nhai"}""");
        Assert.Contains("yêu cầu sửa", t); Assert.Contains("Giao cho dev:\nmột\nhai", t); Assert.DoesNotContain("{", t);
        Assert.Contains("• Viết code (dev)", LiveText.Message("""{"summary":"s","tasks":[{"staff":"dev","title":"Viết code"}]}"""));
        Assert.Equal("if (a) { b }", LiveText.Message("if (a) { b }"));
        Assert.Equal("ổn\n**Kết luận: đạt**", LiveText.Verdict("ổn\nKET_LUAN: DAT"));
        Assert.Equal("**Kết luận: cần sửa**\nhết", LiveText.Verdict("KET_LUAN: CAN_SUA\nhết"));
    }
}
