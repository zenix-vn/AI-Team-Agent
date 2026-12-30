# AI Team Agent

A Windows desktop app that runs **Claude**, **ChatGPT (Codex)** and **Gemini (Antigravity)** as one small software company.

Claude Opus is the project director. It studies your project, splits the job, and gives each part to the cheapest model that can do it well. A model from a different vendor reviews the result, and the director signs it off. You look at the diff and decide whether it goes into your project.

The app drives the official AI command-line tools with accounts you are already signed in to. It needs no AI API keys. The interface is in Vietnamese.

![The staff table in the app](docs/staff.png)

## Contents

- [How it works](#how-it-works)
- [The company](#the-company)
- [Requirements](#requirements)
- [Install and run](#install-and-run)
- [Using the app](#using-the-app)
- [Cost control](#cost-control)
- [Safety](#safety)
- [Customising the staff](#customising-the-staff)
- [Files and settings](#files-and-settings)
- [Architecture](#architecture)
- [Troubleshooting](#troubleshooting)
- [Limitations](#limitations)
- [Roadmap](docs/ROADMAP.md)

## How it works

```mermaid
flowchart TD
    U[You describe a job] --> D[Director: Claude Opus<br/>reads the project, writes the work plan]
    D -->|only a question| Q[Director answers]
    D --> W[Staff do their tasks, one after another]
    W --> R[Review by a model from another vendor]
    R -->|easy job, review passed| P[Ready for you]
    R -->|otherwise| J[Director checks the work and the review]
    J -->|approve| P
    J -->|fix: names who and what| W
    P --> A[You read the diff: apply or discard]
```

1. **Plan.** The director reads the project (read-only) and returns a work plan: difficulty, tasks, who does each one, and who reviews.
2. **Work.** Tasks that edit files run one after another in the same working copy, so staff never overwrite each other. Neighbouring read-only tasks run in parallel. Each person sees the reports of the colleagues before them.
3. **Review.** The reviewer comes from a different vendor than the people who wrote the code. Hard jobs can get two reviewers.
4. **Sign-off.** For medium and hard jobs, or when a review fails, the director resumes its own session and decides: approve, or send it back with instructions to a named person. The number of fix rounds is limited (0 to 3, your choice).
5. **Hand-over.** AI changes stay in a worktree until you press **Gộp vào project** (apply) or discard them. Git actions such as commit and push are separate actions you start from the **Git** page; push asks you to confirm its destination.

If someone cannot work, for example because a plan limit is reached, a stand-in from the staff table takes over. This includes the director.

There are two simpler modes as well:

| Mode | What happens |
|---|---|
| **Công ty** (company) | The full process above |
| **Hỏi cả nhóm** (ask everyone) | Every AI reads the project and answers separately, so you can compare |
| **Một AI làm** (one worker) | One AI does the job, with no review |

In the two simpler modes a very cheap model first rates the difficulty, and the app picks the model from that.

## The company

| Id | Position | Model | Effort | USD per 1M tokens (in / out) | Used for |
|---|---|---|---|---|---|
| `director` | Project director | Claude Opus | medium | 4 / 20 | Research, planning, assigning, sign-off |
| `tech_lead` | Lead engineer | GPT-6.3 Astra | medium | 8 / 40 | The hardest parts, bugs nobody else could fix |
| `senior_dev` | Senior engineer | GPT-6.2 Sol | high | 2 / 10 | Features with many connected parts, refactoring |
| `dev` | Software engineer | GPT-6.2 Sol | medium | 2 / 10 | Ordinary features and bugs |
| `dev2` | Software engineer 2 | Claude Sonnet | medium | 2 / 10 | Same, on the Claude plan; also reviews |
| `junior_dev` | Programmer | GPT-6 Luna | high | 0.10 / 0.50 | Small, clearly described edits |
| `designer` | UI and content specialist | GPT-6.1 Terra | medium | 1 / 5 | Interfaces, layout, long documents |
| `researcher` | Researcher | Gemini Helium | low | 1.50 / 7.50 | Read-only surveys of many files |
| `qa` | Quality inspector | Gemini Helium | medium | 1.50 / 7.50 | Reviewing small and medium jobs |
| `qa_lead` | Head of quality | Gemini 4 Neon | medium | 3 / 15 | Reviewing security, data and concurrency |
| `secretary` | Secretary | Claude Haiku | medium | 0.10 / 0.50 | Change notes, wording, short documents |

The app passes `opus`, `sonnet` and `haiku` to Claude Code, which resolves them to the newest version of each.

Prices are the vendors' public API list prices, checked on 30 December 2026 ([Anthropic](https://platform.claude.com/docs/en/about-claude/pricing), [OpenAI](https://help.openai.com/en/articles/20001415-chatgpt-rate-card-for-enterprise-usd-pricing), [Google](https://aistudio.google.com/docs/pricing)). The positions follow the vendors' own descriptions of their models plus our judgement; they are not the result of a benchmark. You can [change them](#customising-the-staff).

Two models are left out on purpose. Claude Fable needs extra usage credits on some Claude plans. Gemini 4 Carbon costs more than Neon, and [one published coding test](https://bito.ai/blog/gemini-4-neon-vs-carbon-hydrogen/) found it about as accurate but much slower.

## Requirements

- Windows 10 or 11, 64-bit
- [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0) to run, or the .NET 9 SDK to build
- [Git](https://git-scm.com/) 2.40 or newer
- At least one of these CLIs, signed in. Reviews need at least two.

| AI | CLI | Where the app looks | Install |
|---|---|---|---|
| Claude | Claude Code | `PATH`, `~/.local/bin`, the Claude desktop app, the VS Code extension | `winget install Anthropic.ClaudeCode` |
| ChatGPT | Codex | `PATH`, the Codex app from the Microsoft Store | `winget install OpenAI.Codex` |
| Gemini | Antigravity CLI (`agy`) | `PATH`, `%LOCALAPPDATA%\agy\bin` | `winget install Google.AntigravityCLI` |

The app shows an install or sign-in button for any AI that is not ready. Google replaced Gemini CLI with Antigravity CLI for personal accounts, so the old `gemini` command is not used.

## Install and run

```powershell
git clone https://github.com/zenix-vn/AI-Team-Agent.git
cd AI-Team-Agent
pwsh ./build.ps1      # runs the tests, then builds dist/AITeam.exe
./dist/AITeam.exe
```

`build.ps1` needs the .NET 9 SDK.

## Using the app

The left navigation has eight pages: **Tổng quan** (overview), **Dự án** (projects), **Làm việc** (run AI work), **Git**, **Thiết kế** (design), **Lịch sử** (history), **Nhân sự** (staff), and **Cài đặt** (settings). The project selector at the top chooses the active project.

1. On **Dự án**, add/import a folder, create a project, or clone a repository. Creating a project initializes Git on `main` and requires Git identity to be configured.
2. On **Cài đặt**, wait for the AI CLIs you want to use to show **Sẵn sàng**. Choose a theme here too.
3. On **Làm việc**, choose a mode, enter a request, and press **Chạy** or `Ctrl+Enter`. Review the plan, live output, diff, and estimated cost. Press **Dừng** to cancel a running task.
4. In the **Thay đổi** tab, read each file's diff and untick files you do not want. Press **Gộp vào project** to apply, or **Bỏ thay đổi** to discard. A follow-up request continues from the same working copy. If you close the app first, the pending changes are there when you open the project again.
5. On **Git**, inspect status, diffs, commits, and branches, then use the available Git actions. Commit, push, repository creation, and pull request creation require you to press the relevant action; push shows its destination for confirmation. GitHub actions require the optional GitHub CLI (`gh`) and a signed-in account.
6. On **Thiết kế**, request a PNG/JPG image, SVG logo, or HTML/CSS mockup. Image creation uses Codex and succeeds only when its configured CLI/model has a working image-generation tool available; otherwise the run reports the missing capability. Choose **Xem và gộp…** to review the entire pending diff in **Làm việc → Thay đổi**, then press **Gộp vào project** to apply it.
7. On **Lịch sử**, review completed, stopped, or failed runs and their estimated cost. **Nhân sự** and **Cài đặt** let you manage staff/model preferences and CLI readiness.

## Cost control

- The director is told to use the cheapest suitable person and as few tasks as possible, because every extra person has to read the project again.
- Easy jobs that pass review skip the director's second look.
- Expensive models are used when the director asks for them or when cheaper work fails review.
- When the same person fixes their own work, the app resumes their session so cached input is reused. A different model always starts a new session.
- Every run ends with a cost list per step.

The dollar figures are estimates at API list prices, meant for comparing runs. With a subscription you are not billed these amounts; the work counts against your plan limits.

Before starting a CLI, the app removes variables such as `ANTHROPIC_API_KEY`, `OPENAI_API_KEY` and `GEMINI_API_KEY` from its environment, so a run does not switch to API billing because one of them is set.

## Safety

**Projects with Git** (at least one commit): the company works in a separate Git worktree that starts from your project as it is now, including changes you have not committed. Your files, staging area and branches are not touched when it starts.

- Your project changes only when you press **Gộp vào project**.
- If you edited the project in the meantime, the app does a three-way merge, so edits in different places are both kept.
- If both sides changed the same lines, nothing is applied. The app offers to let the company merge the two versions in the working copy; you then read the result and apply it.
- New files over 50 MB are left out of the working copy, and the app tells you which.
- Files ignored by Git, such as `node_modules` or `.env`, are not in the working copy, so some builds or tests cannot run there.

**Projects without Git**: the AIs edit the folder directly and the app cannot undo it. It asks first.

What each CLI may do:

| AI | Read-only steps | Editing steps |
|---|---|---|
| Claude | Only the Read, Glob and Grep tools | `--permission-mode auto` |
| Codex | `read-only` sandbox | `workspace-write` sandbox, no approvals |
| Gemini | `--mode plan` | `--mode auto` |

The app never uses the "skip all permissions" flags. MCP connections such as Gmail or Drive are switched off for Claude. If a read-only step changes files anyway, the app shows a warning.

AI-written code can be wrong even after review. Read the diff before you apply it.

## Customising the staff

Press **Sửa bảng nhân sự…** in the staff tab. The app creates `%LOCALAPPDATA%\AiTeam\models.json` and opens it. Save it, then press **Kiểm tra lại** (check again).

```json
{
  "Id": "dev",
  "Title": "Kỹ sư phần mềm",
  "Agent": "Codex",
  "Model": "gpt-6.2-sol",
  "Effort": "medium",
  "Duties": "Tính năng và lỗi thông thường",
  "CanWrite": true,
  "CanReview": true,
  "Backup": ["dev2", "qa"],
  "EscalateTo": "senior_dev"
}
```

- `Staff`: the company. The first entry is the director. The director reads `Duties` and the price when choosing, so describe strengths there.
- `Backup`: who stands in, in order.
- `EscalateTo`: who takes over after a failed review if the director gives no decision.
- `Routes` and `Order`: model choice for the two simpler modes, by difficulty (easy, medium, hard).
- `Models`: prices used for estimates.

Delete the file to return to the defaults. If a Codex or Gemini model is no longer offered to your account, the app lets that CLI use its default model.

To force one model for everything a given AI does, type its name in **Ép model** in the left column.

## Files and settings

Everything is in `%LOCALAPPDATA%\AiTeam`:

| Path | Content |
|---|---|
| `settings.json` | Appearance, working mode, model choices and recent projects |
| `models.json` | Your staff table, if you made one |
| `projects.json` | The project list |
| `nhat-ky\` | A Markdown log and a small JSON summary of every run |
| `worktrees\` | Working copies that are not applied or discarded yet |

Set the environment variable `AITEAM_DATA_DIR` to an absolute path to keep this data somewhere else, for example while testing.

Optional: set `HubFile` in `settings.json` to a JSON file shaped like `{"projects":[{"path":"C:\\code\\app"}]}` to import new folders at every startup. Recent folders are imported only on first setup. Removed paths stay excluded until you add them manually.

## Architecture

C# and WPF on .NET 9, with no third-party runtime packages.

| Area | Files | Role |
|---|---|---|
| Core orchestration | `src/AiTeam.Core/Agents.cs`, `Company.cs`, `Team.cs`, `Catalog.cs` | CLI discovery and execution, task routing, review, staff, and cost estimates |
| Project workspaces | `src/AiTeam.Core/Workspace.cs`, `Recovery.cs`, `Projects.cs`, `History.cs` | Snapshots, worktrees, three-way merge, reopening pending work, project list, and run history |
| Git and GitHub | `src/AiTeam.Core/GitService.cs`, `GitHubService.cs` | Local Git and optional GitHub CLI operations |
| Design | `src/AiTeam.Core/Design.cs` | Design request validation and generated asset checks |
| Desktop UI | `src/AiTeam/` | WPF application, navigation, and pages |
| Tests | `tests/AiTeam.Tests/` | xUnit tests with fake AIs and temporary Git repositories |

Run the tests with `dotnet test tests/AiTeam.Tests`. They make no AI calls.

Behaviour worth knowing if you change the CLI code (seen with Claude Code 2.1.358, Codex 0.180 and `agy` 1.6.6):

- **Codex on Windows** drops `workspace-write` to read-only unless `windows.sandbox="unelevated"` is set. The app passes it on each run and does not edit your Codex config.
- **Antigravity in plan mode** has a file-reading tool but could not list folders in our tests, so the app sends the file list with the prompt.
- **Antigravity can stop halfway** when a tool is denied and still report `SUCCESS`. The app detects this through `denied_actions` and asks it to continue within the same permissions, at most twice.
- **Token counts are cumulative** when a session is resumed, in all three CLIs. The app subtracts the earlier total.

## Troubleshooting

| Problem | What to do |
|---|---|
| **Chưa có CLI** (no CLI) | Press **Cài CLI**, then **Kiểm tra lại** |
| **Chưa đăng nhập** (not signed in) | Press **Đăng nhập**, finish in the window that opens, then **Kiểm tra lại** |
| An AI reached its limit | Nothing; a stand-in takes over. Untick it to stop trying it |
| Changes cannot be applied | Your project changed in the same place. Answer **Yes** to let the company merge both versions, then review and apply. Your project stays as it is until then |
| A run ends as **Chưa đạt review** | The director's remaining instructions are filled in for you. Press **Chạy** to continue, or read the diff and decide yourself |
| Windows warns about an unknown publisher | The build is not code-signed |

## Limitations

- Windows only, and the interface is Vietnamese only.
- One AI run at a time; editing tasks within a run are sequential.
- GitHub features need `gh`, network access, and an authenticated account. GitHub has only been tested with a local simulation, not against a live account.
- Image creation depends on the image tool of the Codex CLI and your plan. It worked with Codex on 30 December 2026.
- There are no automated UI tests.
- The three-way merge needs Git 2.40 or newer.
- Submodules are not filled in inside the working copy.
- Model names and prices change often. The defaults were checked on 30 December 2026.

This is an independent project, not affiliated with Anthropic, OpenAI or Google. Your use of each CLI is covered by that vendor's terms and plan limits.

## License

No license has been chosen yet, so default copyright applies.

See the [product roadmap](docs/ROADMAP.md) for planned stages and current 0.2 status.
