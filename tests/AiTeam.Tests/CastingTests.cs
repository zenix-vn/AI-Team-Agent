using System.Runtime.CompilerServices;
using AiTeam.Core;
using Xunit;

/// <summary>Tên nhân viên phải hợp với hình nhân vật.</summary>
public class CastingTests
{
    static string Assets([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "src", "AiTeam", "Assets", "office");
    static bool Woman(string art) => Casting.Looks.Values.SelectMany(l => l).First(l => l.Art == art).Woman;

    [Fact] public void Every_name_matches_the_picture_and_is_unique()
    {
        Assert.Empty(Casting.Men.Intersect(Casting.Women));
        var staff = ModelCatalog.Default().Staff.Select(s => s.Id).Append("tu_them").ToList();
        var names = new List<string>();
        foreach (var (id, i) in staff.Select((id, i) => (id, i)))
            for (var n = 0; n < 6; n++)
            {
                var name = Casting.Name(id, i, staff.Count, n);
                Assert.Equal(Woman(Casting.Look(id, name)), Casting.IsWoman(name));
                names.Add(name);
            }
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.NotEqual(Casting.Look("dev", Casting.Name("dev", 4, 15, 0)), Casting.Look("dev", Casting.Name("dev", 4, 15, 1)));
    }

    [Fact] public void Every_staff_member_and_picture_is_cast()
    {
        Assert.All(ModelCatalog.Default().Staff, s => Assert.True(Casting.Looks.ContainsKey(s.Id), s.Id));
        Assert.All(Casting.Looks.Values.SelectMany(l => l), l => Assert.True(File.Exists(Path.Combine(Assets(), l.Art + "_1.png")), l.Art));
    }

    [Fact] public void Names_in_old_boards_are_corrected()
    {
        Job J(string id, string staff, string person) => new(id, "", "", "", "", person, null, "", JobState.Done, [], [], "", null, TimeSpan.Zero, null, "", true, staff);
        var old = new CompanyBoard("r", DateTimeOffset.Now, CompanyStage.Delivered, null, "", [J("1", "qa", "Quân"), J("2", "qa", "Quân"), J("3", "dev", "Lan"), J("4", "director", "An"), J("5", "tester", "")], 0, "", [], [], CompanyStage.Delivered);
        var jobs = Casting.Fix(old).Jobs;
        Assert.True(Casting.IsWoman(jobs[0].Person)); Assert.Equal(jobs[0].Person, jobs[1].Person);
        Assert.Equal(["Lan", "An", ""], jobs.Skip(2).Select(j => j.Person)); // Lan là hình nữ của chức vụ này
        Assert.Equal(("dev_b", "director"), (Casting.Look("dev", "Lan"), Casting.Look("director", "An")));
    }
}
