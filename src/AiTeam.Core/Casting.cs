namespace AiTeam.Core;

/// <summary>Ghép tên với hình nhân vật: hình nam thì tên nam, hình nữ thì tên nữ. Mọi nhân viên đều là model AI, tên chỉ để phân biệt người.</summary>
public static class Casting
{
    // Chỉ dùng tên mà người Việt nghe là biết nam hay nữ. Tên dùng cho cả hai (An, Bình, Giang, Khánh, Linh, Minh, Tâm, Tú...) thì bỏ.
    public static readonly string[] Men =
    [
        "Dũng", "Hải", "Hiếu", "Hùng", "Khoa", "Long", "Nam", "Nghĩa", "Phong", "Phúc", "Quân", "Quang", "Sơn", "Thắng", "Thành", "Tiến",
        "Toàn", "Trí", "Trung", "Tuấn", "Tùng", "Việt", "Vinh", "Đạt", "Đức", "Cường", "Duy", "Huy", "Hoàng", "Kiên", "Mạnh", "Thịnh"
    ];
    public static readonly string[] Women =
    [
        "Chi", "Hạnh", "Hoa", "Hương", "Lan", "Mai", "My", "Nga", "Ngân", "Nhi", "Quỳnh", "Thảo", "Thu", "Thủy", "Trang", "Uyên",
        "Vân", "Vy", "Yến", "Diệp", "Hằng", "Hồng", "Huyền", "Loan", "Ly", "Nguyệt", "Nhung", "Oanh", "Thúy", "Trâm", "Trinh", "Tuyết"
    ];

    /// <summary>Các hình của từng chức vụ trong Assets/office, và hình đó có phải nữ không. Người thứ hai cùng chức vụ dùng hình thứ hai, nếu có.</summary>
    public static readonly IReadOnlyDictionary<string, (string Art, bool Woman)[]> Looks = new Dictionary<string, (string, bool)[]>
    {
        ["director"] = [("director", false)],
        ["analyst"] = [("analyst", true)],
        ["tech_lead"] = [("tech_lead", false)],
        ["senior_dev"] = [("senior_dev", true)],
        ["dev"] = [("dev", false), ("dev_b", true)],
        ["dev2"] = [("dev2", false)],
        ["junior_dev"] = [("junior_dev", false), ("junior_dev_b", true)],
        // Không dùng designer_b: nam có ria nhưng búi tóc, lúc cầm cốc thì ria bị che nên trông như nữ.
        ["designer"] = [("designer", true), ("junior_dev", false)],
        ["artist"] = [("artist", true)],
        ["cutter"] = [("cutter", false)],
        ["researcher"] = [("researcher", false)],
        ["tester"] = [("tester", false), ("tester_b", true)],
        ["qa"] = [("qa", true)],
        ["qa_lead"] = [("qa_lead", true)],
        ["secretary"] = [("secretary", false)]
    };

    /// <summary>Chức vụ người dùng tự thêm thì mượn hình kỹ sư.</summary>
    static (string Art, bool Woman)[] Of(string staff) => Looks.TryGetValue(staff, out var l) ? l : Looks["dev"];

    /// <summary>Null: tên không rõ nam hay nữ, hoặc chưa có tên.</summary>
    public static bool? IsWoman(string person) => person.Split(' ')[0] is var first && Women.Contains(first) ? true : Men.Contains(first) ? false : null;

    /// <summary>Hình của một người, chọn theo tên họ.</summary>
    public static string Look(string staff, string person = "") =>
        IsWoman(person) is { } woman && Of(staff).FirstOrDefault(l => l.Woman == woman).Art is { } art ? art : Of(staff)[0].Art;

    /// <summary>Tên của người thứ nth (từ 0) trong một chức vụ. Hai người bất kỳ không trùng tên, và một người giữ một tên qua các dự án.</summary>
    public static string Name(string staff, int staffIndex, int roles, int nth)
    {
        var looks = Of(staff);
        var pool = looks[nth % looks.Length].Woman ? Women : Men;
        var i = Math.Max(0, staffIndex) + nth / looks.Length * Math.Max(1, roles);
        return pool[i % pool.Length] + (i < pool.Length ? "" : " " + (i / pool.Length + 1));
    }

    /// <summary>Hồ sơ lưu từ bản cũ đặt tên không theo hình: ai không có hình hợp với tên thì đổi tên.</summary>
    public static CompanyBoard Fix(CompanyBoard board)
    {
        var used = board.Jobs.Select(j => j.Person).ToHashSet();
        var renamed = new Dictionary<string, string>();
        foreach (var j in board.Jobs)
            if (!renamed.ContainsKey(j.Person) && IsWoman(j.Person) is { } woman && Of(j.Staff).All(l => l.Woman != woman))
                used.Add(renamed[j.Person] = (woman ? Men : Women).FirstOrDefault(n => !used.Contains(n)) ?? j.Person);
        return renamed.Count == 0 ? board : board with { Jobs = board.Jobs.Select(j => renamed.TryGetValue(j.Person, out var name) ? j with { Person = name } : j).ToArray() };
    }
}
