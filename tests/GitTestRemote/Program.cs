using System.Diagnostics;

// Khi được chỉ định làm gh giả, chỉ trả dữ liệu mẫu cho đúng các tham số dự kiến.
if (args.Length > 0 && args[0] is "--version" or "auth" or "issue" or "pr" or "repo")
{
    Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
    var response = args switch
    {
        ["--version"] => "gh test",
        ["auth", "status", "--active"] => "Đã đăng nhập",
        ["issue", "list", "--state", "all", "--limit", "30", "--json", "number,title,state,url,updatedAt"] =>
            """[{"number":4,"title":"Lỗi","state":"OPEN","url":"https://offline.invalid/4","updatedAt":"2025-01-01T00:00:00Z"}]""",
        ["pr", "list", "--state", "all", "--limit", "30", "--json", "number,title,state,url,updatedAt,headRefName,baseRefName,isDraft"] =>
            """[{"number":5,"title":"Sửa","state":"OPEN","url":"https://offline.invalid/5","updatedAt":"2025-01-02T00:00:00Z","headRefName":"fix","baseRefName":"main","isDraft":true}]""",
        ["pr", "create", "--title", "Tiêu đề có dấu", "--body-file", "-", "--head", "fix", "--base", "main"]
            when Console.In.ReadToEnd() == "Nội dung\nhai dòng" => "https://offline.invalid/6",
        ["repo", "create", "team/du-an", "--private", "--source=.", "--remote=origin"] => "https://offline.invalid/du-an",
        _ => null
    };
    if (response == null) return 1;
    Console.WriteLine(response);
    return 0;
}

// Remote helper chỉ dùng trong test. Nối Git với repo bare cục bộ qua stdin/stdout,
// kể cả khi môi trường Windows không chạy được sh của transport file.
var bare = Environment.GetEnvironmentVariable("AITEAM_TEST_BARE");
if (bare == null || !Directory.Exists(bare) || Console.ReadLine() != "capabilities") return 1;
Console.Write("connect\n\n");
Console.Out.Flush();
var service = Console.ReadLine() switch
{
    "connect git-upload-pack" => "upload-pack",
    "connect git-receive-pack" => "receive-pack",
    _ => null
};
if (service == null) return 1;
Console.Write("\n");
Console.Out.Flush();
var psi = new ProcessStartInfo("git") { UseShellExecute = false, WorkingDirectory = bare };
psi.Environment.Remove("GIT_DIR");
psi.Environment.Remove("GIT_WORK_TREE");
psi.ArgumentList.Add(service);
psi.ArgumentList.Add(".");
using var git = Process.Start(psi)!;
git.WaitForExit();
return git.ExitCode;
