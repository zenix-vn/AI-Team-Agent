<img src="docs/icon.png" width="112" alt="AI Team icon: three AI teammates behind one laptop">

# AI Team Agent

**Your own software company, staffed by Claude, ChatGPT and Gemini.**

AI Team Agent is a Windows desktop app that simulates a professional software company. You are the client: you describe what you want in plain words. The company analyses the request, designs the project and asks for your approval. It then designs the interface, shows it to you, and only writes the code once you agree. After testing, it hands you the product to accept.

The app drives the official command-line tools of Claude Code, Codex and Antigravity with the plans you are already signed in to. It needs no AI API keys. The interface is in Vietnamese.

![The office: six departments at work while the employees who run on ChatGPT are on sick leave (sample data)](docs/company.png)

- **A real process with gates.** Twelve stages from reception to delivery. You approve three things: the project design, the interface and the finished product. Your feedback is analysed, written into the project documents and presented again.
- **Fifteen positions in six departments.** Each position runs on the model that suits it, from Claude Opus as technical director down to very cheap models for small edits.
- **Work in parallel.** Several designers, engineers and testers work at the same time, each on a separate copy, and the app joins the parts.
- **Design first, then slicing.** Designers deliver finished screens as pictures. Slicers cut them into assets and a static mockup, and engineers build on that mockup.
- **Sick leave.** When a model runs out of its plan limit, the employees who run on it go on leave until the limit resets and colleagues take over the unfinished work.
- **An office you can watch.** Cartoon employees sit at their desks and show what each AI is really doing, with progress, project file, test results and cost.
- **Telegram.** Connect your own bot to get updates, give jobs and approve each step from your phone.
- **It learns.** After a project the director holds a retrospective and improves the working rules and the staff for the next one. What the company learns stays when you replace an AI.
- **You keep control.** In a project with Git, the work stays in a separate copy until you read the diff and apply it.

It also manages your list of projects, everyday Git and GitHub actions, a small design studio and the history of every run.

## Contents

- [How it works](#how-it-works)
- [The company](#the-company)
- [Sick leave: what happens at a plan limit](#sick-leave-what-happens-at-a-plan-limit)
- [A company that improves itself](#a-company-that-improves-itself)
- [Requirements](#requirements)
- [Install and run](#install-and-run)
- [Updates](#updates)
- [Using the app](#using-the-app)
- [Telegram](#telegram)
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
    U[You describe a job] --> RC[Director receives it<br/>and briefs the analysts]
    RC --> A[Analyst: requirements<br/>and acceptance criteria]
    A -->|only a question| Q[Answer, no changes]
    A -->|small job| W1[One worker]
    W1 --> R1[Review]
    R1 -->|passed| CA
    R1 -->|not passed| DA
    A --> D[Director: project design]
    D --> CL{You approve<br/>the project design}
    CL -->|feedback| RC
    CL -->|approved| BR[Departments analyse their part,<br/>then the director splits the tasks]
    BR --> UI[Interface design<br/>several designers at once]
    UI --> DR{Director approves<br/>the design}
    DR -->|fix| UI
    DR -->|approved| CD{You approve<br/>the interface}
    CD -->|feedback updates<br/>the documents| UI
    CD -->|approved| SL[Slicing: assets and<br/>a static mockup]
    SL --> C[Coding<br/>several engineers at once]
    C --> T[Testing and code review]
    T --> DA{Director acceptance}
    DA -->|parallel fixes| C
    DA -->|accepted| CA{Your acceptance}
    CA -->|feedback becomes tasks| C
    CA -->|accepted| DL[Delivery: you read the diff,<br/>then apply or discard]
```

1. **Reception and requirement analysis.** The director receives your request and tells the analysts what to look out for. The analyst reads the project (read-only) and writes a project file: description, goals, requirements with acceptance criteria, and the assumptions made where your request was not clear. A plain question is simply answered.
2. **Project design.** The director writes a design you can read without technical knowledge: the screens or main parts, how people move through them, the technology and why, what is left out this time, and the risks.
3. **You approve the project design.** The company waits for you. Feedback goes back to the director and the analysts, who update the project file and the design. They are presented again with a list of what was added.
4. **Department analysis.** Once you agree, the design, engineering and testing departments analyse their own part at the same time and write an interface brief, a technical design and a test plan. The director then splits the work into at most 12 tasks, saying who does each one and who reviews.
5. **Interface design.** If the job changes the interface, designers work on it first, in parallel. The director approves the design or sends it back, with at least one fix round.

   For new screens the designers deliver finished pictures, the way a design team hands over Photoshop files: `thiet-ke/<screen>.png` plus notes with colours, fonts, states and the exact text.
6. **You approve the interface.** The pictures are shown in the app, and nothing is coded before you agree. Feedback goes through the director and the analysts again and updates the project file. The designers change the pictures, and the remaining tasks are split again if the scope changed.

   ![The interface is ready and waits for the client's approval (sample data)](docs/review.png)
7. **Slicing.** Interface slicers cut the approved pictures into assets (images, icons, colour and type variables) and rebuild each screen as a static mockup inside the real product files, then compare it with the picture. They list the assets in `thiet-ke/asset-*.md`. Engineers reuse that mockup and only add data and logic. The director skips this step for small interface changes.
8. **Coding.** Tasks that do not depend on each other run at the same time, each on its own desk (see below).
9. **Testing.** Testers write cases from the acceptance criteria and run them on throwaway copies, so their scripts stay out of the product. At the same time a model from another vendor reviews the code (hard jobs can get two reviewers). If all three vendors wrote code, the one that wrote the least reviews.
10. **Director acceptance.** The director checks the requirements against the reports, test results and diff, then accepts or hands out fixes, which also run in parallel. The number of fix rounds is limited (0 to 3, your choice).
11. **You accept the product.** You can open the working copy and try the product. Feedback is turned into tasks, tested again and presented again.
12. **Delivery.** AI changes stay in a worktree until you press **Gộp vào project** (apply) or discard them. Git actions such as commit and push are separate actions you start from the **Git** page; push asks you to confirm its destination.

**Small jobs** take a short lane: one worker plus a reviewer, with no director planning, no testers and, if the review passes, no director acceptance. Steps 3 and 11 still apply.

Untick **Trình tôi duyệt** (present to me for approval) to run without steps 3, 6 and 11. It is ticked by default.

**Desks.** In a project with Git, parallel employees each work in a separate Git worktree created from the shared copy. Finished work is joined back with a three-way merge, one person at a time. If it conflicts, the shared copy is left as it was and the same person merges on their own desk, so the shared copy never gets conflict markers from a join. When there is only one task, it is done directly in the shared copy. Projects without Git run one task after another.

If someone cannot work, for example because a plan limit is reached, a stand-in from the staff table takes over, the director included. See [Sick leave](#sick-leave-what-happens-at-a-plan-limit).

The working modes are:

| Mode | What happens |
|---|---|
| **Công ty phần mềm** (software company) | The process above |
| **Hỏi cả nhóm** (ask everyone) | Every AI reads the project and answers separately, so you can compare |
| **Một AI làm** (one worker) | One AI does the job, with no review |

In the two simpler modes a very cheap model first rates the difficulty, and the app picks the model from that.

## The company

| Id | Position | Department | Model | Effort | USD per 1M tokens (in / out) | Used for |
|---|---|---|---|---|---|---|
| `director` | Technical director | Management | Claude Opus | medium | 4 / 20 | Design, task split, approval and acceptance |
| `analyst` | Business analyst | Analysis | Claude Sonnet | medium | 2 / 10 | Requirements and acceptance criteria |
| `researcher` | Researcher | Analysis | Gemini Helium | low | 1.50 / 7.50 | Read-only surveys of many files |
| `designer` | Interface designer | Design | GPT-6.1 Terra | medium | 1 / 5 | Finished screen designs, layout, SVG logos and icons |
| `artist` | Graphic artist | Design | GPT-6 Luna | high | 0.10 / 0.50 | PNG images, using Codex image generation |
| `cutter` | Interface slicer | Design | GPT-6.2 Sol | medium | 2 / 10 | Cutting designs into assets and a static mockup |
| `tech_lead` | Lead engineer | Engineering | GPT-6.3 Astra | medium | 8 / 40 | The hardest parts, bugs nobody else could fix |
| `senior_dev` | Senior engineer | Engineering | GPT-6.2 Sol | high | 2 / 10 | Features with many connected parts, refactoring |
| `dev` | Software engineer | Engineering | GPT-6.2 Sol | medium | 2 / 10 | Ordinary features and bugs |
| `dev2` | Software engineer 2 | Engineering | Claude Sonnet | medium | 2 / 10 | Same, on the Claude plan; also reviews |
| `junior_dev` | Programmer | Engineering | GPT-6 Luna | high | 0.10 / 0.50 | Small, clearly described edits |
| `tester` | Tester | Quality | Gemini Helium | medium | 1.50 / 7.50 | Test cases from acceptance criteria |
| `qa` | Quality inspector | Quality | Gemini Helium | medium | 1.50 / 7.50 | Reviewing small and medium jobs |
| `qa_lead` | Head of quality | Quality | Gemini 4 Neon | medium | 3 / 15 | Reviewing security, data and concurrency |
| `secretary` | Document editor | Documentation | Claude Haiku | medium | 0.10 / 0.50 | README, guides, change notes, wording |

A position is not a single person: several people in the same position can work at the same time, each under their own name.

The app passes `opus`, `sonnet` and `haiku` to Claude Code, which resolves them to the newest version of each.

Prices are the vendors' public API list prices, checked on 30 December 2026 ([Anthropic](https://platform.claude.com/docs/en/about-claude/pricing), [OpenAI](https://help.openai.com/en/articles/20001415-chatgpt-rate-card-for-enterprise-usd-pricing), [Google](https://aistudio.google.com/docs/pricing)). The positions follow the vendors' own descriptions of their models plus our judgement; they are not the result of a benchmark. You can [change them](#customising-the-staff).

Two models are left out of the default staff on purpose. Claude Fable needs extra usage credits on some Claude plans. Gemini 4 Carbon costs more than Neon, and [one published coding test](https://bito.ai/blog/gemini-4-neon-vs-carbon-hydrogen/) found it about as accurate but much slower.

## Sick leave: what happens at a plan limit

Leave follows real calls. When the app calls a model and the CLI answers that its plan limit is used up, the employees who run on that model go on sick leave until the limit resets. Employees on other models of the same AI stay at work until their own model is called and refused, because some limits cover one model and others the whole account. When the whole account is out, the director is told to prefer another AI.

- **Notice.** The run log says who is off, why and when they return. The return time comes from the CLI, and from then on the model is called again. If the CLI gives no time, the app tries again when a nearly used-up limit from its last report resets, or after an hour if it knows of none.
- **Handover.** A stand-in takes over at the same desk, with the unfinished files still there and a note to continue instead of starting again.
- **Acting director.** If the director is off, a senior employee acts as director and receives the approved design. The director takes over again after returning.
- **No stand-in.** Only the graphic artist can be irreplaceable by default. The company waits up to 30 minutes for a missing person, otherwise it leaves room for the missing pictures and reports them as unfinished.
- **Everyone is off.** The company closes and reopens by itself when the first AI returns, for a wait of up to six hours. Keep the app running. If the wait would be longer, the run ends and says when each AI is back.
- **Other absences.** An expired sign-in lasts until you sign in again. Network failures and overloaded servers count as a three-minute break. These apply to every employee on that AI.

The **Lịch nghỉ** (leave schedule) tab and the **Nhân sự** page show who is off, who covers for whom and, for Claude and Codex, how much of each limit is left. `agy` does not report its remaining limit. Press **Gọi đi làm lại** (call back to work) if you know a limit has already reset. When an AI has used 90% of a limit, the director is told to give it less work.

## A company that improves itself

The company is meant to outlast any single AI. What it knows is kept in a **company handbook** on your computer and belongs to the company and its positions, not to the model that holds a position today. You see it on the **Sổ tay** page.

![The handbook page: results, identity and the lessons in use (sample data)](docs/handbook.png)

**What is in the handbook**

- **Identity**: who the company is and how it works. Every employee reads it before each job. Only you can change it.
- **Lessons**: short rules for one stage, one position or everyone, including what you as the client like.
- **Changes**: what the company changed about itself, with the evidence and an undo button.
- **Results**: fix rounds, feedback, tests and cost of each project, and how each model did in each position.

**After each project** the director holds a retrospective. It compares the result with earlier projects, and may add, edit or drop lessons, change an employee's model, effort, duties or stand-ins, hire for a new position, and undo earlier changes that did not help. The changes apply from the next project. Small jobs that went smoothly are skipped. In two trial runs with Claude Opus as director, a retrospective cost about $0.08 at API list prices.

**Replacing an AI.** On the **Nhân sự** page, open the **⋯** menu and choose **Thay AI hoặc model…** to replace one model, or everything from one vendor, in all positions at once. The newcomer gets a handover note, the identity and the lessons of its position, and carries on with the same process. A lesson about the quirk of one model is stored with that model and stops applying when the model changes. The graphic artist stays on Codex, the only one of the three used for pictures.

**What the company cannot change by itself**

- The approval, testing, review and acceptance steps. Proposed lessons that appear to weaken them are rejected.
- Which positions may edit files, and the director's AI and model.
- The default positions: it can adjust them but not remove them. It can hire at most five more.
- Rules you wrote yourself.
- More than three lessons, two staff changes and two undos per project. Every change needs a reason taken from the project's figures.
- Its own program code. New versions of the app come from [updates](#updates).

Turn off **Tự hoàn thiện sau mỗi dự án** on the **Sổ tay** page to stop the retrospectives. The lessons already learned stay in use until you remove them.

## Requirements

- Windows 10 or 11, 64-bit
- Nothing else for the downloaded app: .NET is included. Building from source needs the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).
- [Git](https://git-scm.com/) 2.40 or newer
- At least one of these CLIs, signed in. Reviews need at least two.

| AI | CLI | Where the app looks | Install |
|---|---|---|---|
| Claude | Claude Code | `PATH`, `~/.local/bin`, the Claude desktop app, the VS Code extension | `winget install Anthropic.ClaudeCode` |
| ChatGPT | Codex | `PATH`, the Codex app from the Microsoft Store | `winget install OpenAI.Codex` |
| Gemini | Antigravity CLI (`agy`) | `PATH`, `%LOCALAPPDATA%\agy\bin` | `winget install Google.AntigravityCLI` |

The app shows an install or sign-in button for any AI that is not ready. Google replaced Gemini CLI with Antigravity CLI for personal accounts, so the old `gemini` command is not used.

## Install and run

Download `AITeam.exe` from the [latest release](https://github.com/zenix-vn/AI-Team-Agent/releases/latest) and open it. There is no installer. The file is not code-signed, so Windows SmartScreen may warn you the first time: choose **More info**, then **Run anyway**.

To build it yourself:

```powershell
git clone https://github.com/zenix-vn/AI-Team-Agent.git
cd AI-Team-Agent
pwsh ./build.ps1      # runs the tests, then builds dist/AITeam.exe
./dist/AITeam.exe
```

`build.ps1` needs the .NET 9 SDK, and `dist/AITeam.exe` uses the .NET 9 Desktop Runtime installed with it. `pwsh ./build.ps1 -Release` also builds the standalone `dist/release/AITeam.exe`. The icon is drawn by `tools/make_icon.py`.

## Updates

The app looks for a new [release](https://github.com/zenix-vn/AI-Team-Agent/releases) when it starts and every six hours. It downloads the new `AITeam.exe` in the background, compares its SHA-256 checksum with the one GitHub publishes, and swaps the file when you close the app. It never replaces itself while it is running. Your projects, settings, staff and handbook are kept.

**Cài đặt → Giới thiệu** shows the state, checks on demand and can restart into the new version. Turn off **Tự cập nhật** there to stop automatic checks. The checksum detects a damaged or altered download; it is not a code signature. The app needs write access to its own folder to update.

## Using the app

The left navigation has nine pages: **Tổng quan** (overview), **Dự án** (projects), **Làm việc** (run AI work), **Git**, **Thiết kế** (design), **Lịch sử** (history), **Nhân sự** (staff), **Sổ tay** (company handbook), and **Cài đặt** (settings). The project selector at the top chooses the active project.

1. On **Dự án**, add/import a folder, create a project, or clone a repository. Creating a project initializes Git on `main` and requires Git identity to be configured.
2. On **Cài đặt**, wait for the AI CLIs you want to use to show **Sẵn sàng**. Choose a theme here too.
3. On **Làm việc**, choose a mode, enter a request, and press **Chạy** or `Ctrl+Enter`. In company mode you can also set the number of fix rounds, the number of people working at once (**Người làm cùng lúc**, 1–8, default 4) and **Trình tôi duyệt**. Press **Dừng** to cancel a running task.

   The **Công ty** tab shows the stages, the design pictures, every document with its versions, each department's jobs, the project file and the details of the employee you click. When the company waits for you, type feedback and press **Gửi góp ý**, or approve with **Đồng ý, bắt đầu làm** (project design), **Duyệt giao diện** (interface) or **Nghiệm thu** (product). The office is a live picture of the run: a character types only while that AI is really working, the speech bubble shows its current step, and an empty desk means that person is on leave. Animations are off when Windows animations are off.
4. In the **Thay đổi** tab, read each file's diff and untick files you do not want. Press **Gộp vào project** to apply, or **Bỏ thay đổi** to discard. A follow-up request continues from the same working copy. If you close the app first, the pending changes are there when you open the project again.
5. On **Git**, inspect status, diffs, commits, and branches, then use the available Git actions. Commit, push, repository creation, and pull request creation require you to press the relevant action; push shows its destination for confirmation. GitHub actions require the optional GitHub CLI (`gh`) and a signed-in account.
6. On **Thiết kế**, request a PNG/JPG image, SVG logo, or HTML/CSS mockup. Image creation uses Codex and succeeds only when its configured CLI/model has a working image-generation tool available; otherwise the run reports the missing capability. Choose **Xem và gộp…** to review the entire pending diff in **Làm việc → Thay đổi**, then press **Gộp vào project** to apply it.
7. On **Lịch sử**, review completed, stopped, or failed runs and their estimated cost. **Nhân sự** and **Cài đặt** let you manage staff/model preferences and CLI readiness.

## Telegram

Optional. With your own Telegram bot you can follow and direct the company from your phone.

**Connect it**

1. In Telegram, open [@BotFather](https://t.me/BotFather). Send `/newbot` to create a bot, or `/mybots` to pick one you have and read its API token.
2. In the app, open **Cài đặt → Telegram**, paste the token and press **Kết nối**.
3. Press **Mở Telegram trên máy này** and then **Start**, or open the bot on your phone and send it the code shown in the app. A code works once and expires after ten minutes.

**What you can do**

- Send a message to give a job. The bot shows the project and the text, and nothing starts until you press **Giao việc**. Plan limits are used as for any other run.
- When the company presents the project design, the interface or the product, the bot sends the project file, the design pictures or the test results. Press the button to approve, or send your feedback as a message.
- `/trangthai` shows progress, `/duan` changes the project and `/dung` stops the run.
- When a run ends, the bot sends the result, the time and the estimated cost.

**Limits and safety**

- The computer must be on and the app open. Messages sent while the app was closed are not carried out; the bot asks you to send them again.
- Only the one paired account is obeyed, and only in a private chat. Everyone else is ignored.
- An approval button belongs to one presentation. An old button cannot approve a newer one.
- Applying changes to your project, committing and pushing can only be done on the computer. Projects without Git cannot be given jobs from Telegram, because the app could not undo them.
- The token is encrypted with your Windows account (DPAPI). Programs running under that account, including the AI CLIs, could still read it. If you think it leaked, revoke it in @BotFather.
- Messages and pictures pass through Telegram's servers, and bot chats are not end-to-end encrypted. Do not connect a bot for projects that must not leave your computer.
- Turn off **Giao việc và duyệt qua Telegram** to receive notifications only.

## Cost control

- The director is told to choose the cheapest person who can do each task well, and to merge very small parts, because every task means reading the project again.
- Small jobs take the short lane.
- Parallel work finishes sooner but uses plan limits faster. Lower **Người làm cùng lúc** to slow it down.
- When the same person fixes their own work, the app resumes their session where it can, so cached input is reused. A different model always starts a new session.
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

- Desks are temporary worktrees under the app data folder and are removed after the run. If you stop a run, the app joins what it can of the unfinished work into the working copy and drops the rest.

**Projects without Git**: the AIs edit the folder directly, one after another, and the app cannot undo it. It asks first. Testers only read and run there.

What each CLI may do:

| AI | Read-only steps | Editing steps |
|---|---|---|
| Claude | Only the Read, Glob and Grep tools | `--permission-mode auto` |
| Codex | `read-only` sandbox | `workspace-write` sandbox, no approvals |
| Gemini | `--mode plan` | `--mode auto` |

Testers get editing permissions on their throwaway copy so that they can write scripts and run the product. A desk or worktree separates files; it is not a security sandbox.

The app never uses the "skip all permissions" flags. MCP connections such as Gmail or Drive are switched off for Claude. If a read-only step changes files anyway, the app shows a warning.

AI-written code can be wrong even after review. Read the diff before you apply it.

## Customising the staff

![The staff page: who is at work, who is on leave, and who covers (sample data)](docs/staff.png)

Click an employee on the **Nhân sự** page to change their AI, model, effort, duties and stand-ins. To edit everything as text, open the **⋯** menu and choose **Mở file cấu hình** (open the configuration file). The app creates `%LOCALAPPDATA%\AiTeam\models.json` and opens it. After saving, choose **Nạp lại cấu hình** (reload) in the same menu.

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
  "EscalateTo": "senior_dev",
  "Dept": "Phòng Kỹ thuật"
}
```

- `Staff`: the company. The first entry is the director. The director reads `Duties` and the price when choosing, so describe strengths there.
- `Dept`: the department shown on the company page.
- The process looks up some positions by id: `analyst` (the director analyses if it is missing), `tester` (no testing without it), `artist`, `cutter`, `senior_dev`, `dev`, `dev2`, `qa` and `qa_lead`.
- `Backup`: who stands in, in order.
- `EscalateTo`: who takes over after a failed review if the director gives no decision.
- `Routes` and `Order`: model choice for the two simpler modes, by difficulty (easy, medium, hard).
- `Models`: prices used for estimates.

Choose **Đưa tất cả về mặc định** in the menu to return to the defaults; your old file is kept as `models.json.bak`. If a Codex or Gemini model is no longer offered to your account, the app lets that CLI use its default model.

To force one model for everything a given AI does, open **Cài đặt → Thành viên AI → Nâng cao** and set **Luôn dùng model**.

## Files and settings

Everything is in `%LOCALAPPDATA%\AiTeam`:

| Path | Content |
|---|---|
| `settings.json` | Appearance, working mode, model choices, fix rounds, people working at once, approval, self-improvement and update settings, recent projects, and the encrypted Telegram token with the paired account |
| `models.json` | Your staff table, if you made one |
| `projects.json` | The project list |
| `cong-ty\` | The latest company state of each project: project file, jobs, test results |
| `nghi-phep.json` | The leave book: who is off until when, recent absences and the last reported limits |
| `so-tay.json` | The company handbook: identity, lessons, changes, project results and track records |
| `so-tay-cong-ty.md` | The handbook as readable text, written when you choose **Mở dạng văn bản** |
| `cap-nhat\` | Downloaded update |
| `nhat-ky\` | A Markdown log and a small JSON summary of every run |
| `worktrees\` | Working copies that are not applied or discarded yet, and temporary desks next to them |

Set the environment variable `AITEAM_DATA_DIR` to an absolute path to keep this data somewhere else, for example while testing. `AITEAM_TELEGRAM_API` points the Telegram bot at another Bot API server.

Optional: set `HubFile` in `settings.json` to a JSON file shaped like `{"projects":[{"path":"C:\\code\\app"}]}` to import new folders at every startup. Recent folders are imported only on first setup. Removed paths stay excluded until you add them manually.

## Architecture

C# and WPF on .NET 9, with no third-party runtime packages.

| Area | Files | Role |
|---|---|---|
| Core orchestration | `src/AiTeam.Core/Agents.cs`, `Team.cs`, `Catalog.cs` | CLI discovery and execution, working modes, staff, and cost estimates |
| Company process | `src/AiTeam.Core/CompanyRun.cs`, `Company.cs`, `Board.cs` | The stages and parallel scheduling, parsing of plans and verdicts, and the live company state and its storage |
| Names and characters | `src/AiTeam.Core/Casting.cs` | Which picture each position uses, and men's and women's names to match |
| Leave | `src/AiTeam.Core/Leaves.cs` | Reading limit errors and return times, and the leave book |
| Company handbook | `src/AiTeam.Core/Handbook.cs`, `src/AiTeam/Pages/HandbookPage.cs` | Identity, lessons, handover to a new AI, track records, and the limits on what the company may change |
| Updates | `src/AiTeam.Core/Updater.cs`, `src/AiTeam/Pages/UpdatePage.cs` | Checking GitHub Releases, verifying the download and swapping the file |
| Desks | `src/AiTeam.Core/Desks.cs` | Per-employee worktrees and joining them into the shared copy |
| Project workspaces | `src/AiTeam.Core/Workspace.cs`, `Recovery.cs`, `Projects.cs`, `History.cs` | Snapshots, worktrees, three-way merge, reopening pending work, project list, and run history |
| Git and GitHub | `src/AiTeam.Core/GitService.cs`, `GitHubService.cs` | Local Git and optional GitHub CLI operations |
| Design | `src/AiTeam.Core/Design.cs` | Design request validation and generated asset checks |
| Telegram | `src/AiTeam.Core/Telegram.cs`, `TelegramBot.cs`, `TelegramText.cs`, `src/AiTeam/Pages/TelegramPage.cs` | Bot API client, pairing and commands, message texts, and the settings page |
| Desktop UI | `src/AiTeam/`, `Pages/` | WPF application, navigation, the pages and the shared interface kit (`Pages/Ui.cs`) |
| Company page | `src/AiTeam/CompanyPage.cs`, `Views/CompanyView.xaml`, `Office/` | The office scene, stages, approval dialogue, project file, employee details and leave schedule |
| Artwork | `src/AiTeam/Assets/`, `tools/cut_sprites.py` | Characters, rooms, icons and fonts, and the script that cuts the source sheets |
| Tests | `tests/AiTeam.Tests/` | xUnit tests with fake AIs and temporary Git repositories |

Run the tests with `dotnet test tests/AiTeam.Tests`. They make no AI calls.

Behaviour worth knowing if you change the CLI code (seen with Claude Code 2.1.358, Codex 0.180 and `agy` 1.6.6):

- **Codex on Windows** drops `workspace-write` to read-only unless `windows.sandbox="unelevated"` is set. The app passes it on each run and does not edit your Codex config.
- **Antigravity in plan mode** has a file-reading tool but could not list folders in our tests, so the app sends the file list with the prompt.
- **Antigravity can stop halfway** when a tool is denied and still report `SUCCESS`. The app detects this through `denied_actions` and asks it to continue within the same permissions, at most twice.
- **Limits are reported differently.** Claude Code sends `rate_limit_event` in its stream. `codex exec --json` prints no limits, so the app reads them from the session file Codex writes under `~/.codex/sessions`. `agy` only fails with a quota message, which can apply to a single model.
- **Token counts are cumulative** when a session is resumed, in all three CLIs. The app subtracts the earlier total.

## Troubleshooting

| Problem | What to do |
|---|---|
| **Chưa cài CLI** (CLI not installed) | Press **Cài CLI**, then **Kiểm tra lại** |
| **Chưa đăng nhập** (not signed in) | Press **Đăng nhập**, finish in the window that opens, then **Kiểm tra lại** |
| An AI reached its limit | Nothing; it goes on [sick leave](#sick-leave-what-happens-at-a-plan-limit) and a stand-in takes over |
| An AI is still marked as off after you upgraded or signed in | Press **Gọi đi làm lại** on the **Nhân sự** page |
| Changes cannot be applied | Your project changed in the same place. Answer **Yes** to let the company merge both versions, then review and apply. Your project stays as it is until then |
| A run ends as **Chưa đạt review** | The director's remaining instructions are filled in for you. Press **Chạy** to continue, or read the diff and decide yourself |
| Windows warns about an unknown publisher | The build is not code-signed |

## Limitations

- Windows only, and the interface is Vietnamese only.
- One run at a time.
- Parallel work needs Git. A project without Git runs one task after another.
- A plan holds at most 12 tasks.
- GitHub features need `gh`, network access, and an authenticated account. GitHub has only been tested with a local simulation, not against a live account.
- Image creation depends on the image tool of the Codex CLI and your plan. It worked with Codex on 30 December 2026.
- Leave handling is tested with simulated limit errors in the formats the CLIs use. A new wording from a vendor may be treated as an ordinary failure; a stand-in still takes over, but without a return time.
- The twelve-stage process is new in 0.2.2. It is covered by tests and by full runs of the app with a scripted stand-in for Claude; it has not yet been run from start to finish with the real AIs.
- Self-improvement is new in 0.3.0. Retrospectives have been tried with the real Claude Opus on two projects whose other steps were scripted. Whether the lessons make later projects better or cheaper has not been measured.
- Lessons are sent to every AI that works in the company. The director is told to leave out client names, file names and private content, and the app rejects paths and web addresses, but read the **Sổ tay** page if your projects are sensitive.
- Telegram: connecting a real bot and sending messages to it has been tried. Giving jobs and approving have been tested in full with a local stand-in for the Telegram server. The bot reads text only, not pictures, files or voice messages.
- There are no automated UI tests.
- The three-way merge, used by desks and by **Gộp vào project**, needs Git 2.40 or newer.
- Submodules are not filled in inside the working copy.
- Model names and prices change often. The defaults were checked on 30 December 2026.

This is an independent project, not affiliated with Anthropic, OpenAI or Google. Your use of each CLI is covered by that vendor's terms and plan limits.

## License

Released under the [MIT License](LICENSE).

The bundled fonts are subsets of Nunito and Baloo 2, under the SIL Open Font License ([licence files](src/AiTeam/Assets/fonts)). The characters, rooms and icons were generated with Codex image generation for this project.

See the [product roadmap](docs/ROADMAP.md) for planned stages and current status.
