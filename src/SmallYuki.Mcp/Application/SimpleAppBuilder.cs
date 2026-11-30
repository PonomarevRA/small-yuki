using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace SmallYuki.Mcp;

/// <summary>
/// Produces bounded static-web application plans. A plan is held only in memory and can be written once through
/// <see cref="WorkspaceFileWriter"/> after confirmation. Model-generated source is accepted only for the fixed
/// three-file static-web surface and never receives file-system authority itself.
/// </summary>
public sealed class SimpleAppBuilder(WorkspaceFileWriter fileWriter, LocalPolicyStore policy, TimeProvider? clock = null)
{
    private const int MaximumPlans = 32;
    private const int TaskMaximum = 2_000;
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(15);
    private static readonly Regex ProjectNamePattern = new("^[a-z][a-z0-9-]{0,47}$", RegexOptions.CultureInvariant);
    private readonly ConcurrentDictionary<string, StoredPlan> _plans = new(StringComparer.Ordinal);
    private readonly object _proposalGate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly string _workspaceRoot = fileWriter.WorkspaceRoot;

    /// <summary>Creates a preview only. This method does not access the model or write the workspace.</summary>
    public SimpleAppProposal Propose(SimpleAppProposalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var task = TextLimits.Require(request.Task, nameof(request.Task), TaskMaximum);
        var projectName = ValidateProjectName(request.ProjectName);
        var appType = NormalizeAppType(request.AppType);
        var batch = BuildBatch(projectName, appType, task);
        return StoreProposal(projectName, appType, task, batch);
    }

    /// <summary>Creates a preview from bounded model source. Only index.html, styles.css, and app.js are accepted.</summary>
    public SimpleAppProposal ProposeGenerated(SimpleAppProposalRequest request, IReadOnlyList<GeneratedStaticAppFile> generatedFiles)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(generatedFiles);
        var task = TextLimits.Require(request.Task, nameof(request.Task), TaskMaximum);
        var projectName = ValidateProjectName(request.ProjectName);
        var appType = NormalizeAppType(request.AppType);
        return StoreProposal(projectName, appType, task, BuildGeneratedBatch(projectName, generatedFiles));
    }

    private SimpleAppProposal StoreProposal(string projectName, string appType, string task, WorkspaceFileBatch batch)
    {
        var proposalId = Guid.NewGuid().ToString("N");
        var expiresAt = _clock.GetUtcNow().Add(PlanLifetime);
        var targets = CaptureTargets(batch);
        var proposal = CreateProposal(proposalId, projectName, appType, task, batch, targets, expiresAt);
        lock (_proposalGate)
        {
            RemoveExpiredPlans();
            if (_plans.Count >= MaximumPlans)
            {
                throw new InvalidOperationException("Too many pending simple app proposals. Apply or wait for an existing proposal to expire.");
            }

            if (!_plans.TryAdd(proposalId, new StoredPlan(proposal, batch, targets)))
            {
                throw new InvalidOperationException("Could not allocate a simple app proposal. Try again.");
            }
        }

        return proposal;
    }

    /// <summary>Consumes one unexpired plan and applies its fixed file batch through the policy-protected writer.</summary>
    public async Task<SimpleAppApplyResult> ApplyAsync(SimpleAppApplyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Approved)
        {
            throw new InvalidOperationException("Set approved to true to apply a simple app proposal.");
        }

        var proposalId = TextLimits.Require(request.ProposalId, nameof(request.ProposalId), 64);
        await policy.EnsureEnabledAsync(YukiCapability.FileWrite, cancellationToken);
        if (!_plans.TryRemove(proposalId, out var plan))
        {
            throw new InvalidOperationException("The proposal was not found, expired, or has already been applied.");
        }

        if (plan.Proposal.ExpiresAt <= _clock.GetUtcNow())
        {
            throw new InvalidOperationException("The proposal expired. Create a new preview before applying it.");
        }
        var manifest = await fileWriter.ApplyAsync(plan.Batch, plan.Targets.ToDictionary(target => target.Path, target => target.BeforeSha256, StringComparer.Ordinal), cancellationToken);
        return new SimpleAppApplyResult(proposalId, plan.Proposal.ProjectName, plan.Proposal.AppType, manifest);
    }

    private static SimpleAppProposal CreateProposal(string proposalId, string projectName, string appType, string task, WorkspaceFileBatch batch, IReadOnlyList<TargetState> targets, DateTimeOffset expiresAt) =>
        new(
            proposalId,
            projectName,
            appType,
            $"{AppTypeLabel(appType)}: {CreateTitle(task)}",
            DescribeFiles(batch, targets),
            ["Preview does not create files.", "Applying may overwrite existing files in the project folder; review the paths before confirming."],
            expiresAt);

    private static WorkspaceFileBatch BuildBatch(string projectName, string appType, string task)
    {
        var title = CreateTitle(task);
        var htmlTitle = HtmlEncoder.Default.Encode(title);
        var taskForJavaScript = JsonSerializer.Serialize(task);
        var shell = appType switch
        {
            "checklist" => ChecklistMarkup(htmlTitle),
            "notes" => NotesMarkup(htmlTitle),
            "landing" => LandingMarkup(htmlTitle),
            "fishing-game" => FishingGameTemplate.Markup(htmlTitle),
            _ => throw new InvalidOperationException("Unsupported simple app template.")
        };
        var styles = appType == "fishing-game" ? $"{Styles}\n{FishingGameTemplate.Styles}" : Styles;

        return new WorkspaceFileBatch([
            new WorkspaceFileWrite($"{projectName}/index.html", BuildHtml(htmlTitle, shell)),
            new WorkspaceFileWrite($"{projectName}/styles.css", styles),
            new WorkspaceFileWrite($"{projectName}/app.js", BuildJavaScript(appType, taskForJavaScript, projectName))
        ]);
    }

    private static WorkspaceFileBatch BuildGeneratedBatch(string projectName, IReadOnlyList<GeneratedStaticAppFile> generatedFiles)
    {
        const int maximumFileCharacters = 48_000;
        var expected = new[] { "index.html", "styles.css", "app.js" };
        if (generatedFiles.Any(file => file is null))
        {
            throw new InvalidOperationException("Yuki returned an invalid generated file entry.");
        }

        var normalizedFiles = generatedFiles
            .Select(file => new { Path = NormalizeGeneratedSourceName(file.Path), file.Content })
            .ToArray();
        if (normalizedFiles.Any(file => file.Path is null))
        {
            throw new InvalidOperationException("Yuki returned a source path outside the allowed static-app files: index.html, styles.css, and app.js. No files were prepared.");
        }

        var sourceFiles = normalizedFiles
            .Select(file => new GeneratedStaticAppFile(file.Path!, file.Content))
            .ToArray();
        if (sourceFiles.GroupBy(file => file.Path, StringComparer.Ordinal).Any(group => group.Count() > 1))
        {
            throw new InvalidOperationException("Yuki returned more than one version of a required static source file. No files were prepared.");
        }

        var byPath = sourceFiles.ToDictionary(file => file.Path, file => file.Content, StringComparer.Ordinal);
        if (expected.Any(path => !byPath.ContainsKey(path)))
        {
            throw new InvalidOperationException("Yuki did not return all required files: index.html, styles.css, and app.js. No files were prepared.");
        }

        foreach (var (path, content) in byPath)
        {
            if (string.IsNullOrWhiteSpace(content) || content.Length > maximumFileCharacters || ContainsForbiddenStaticWebCapability(content))
            {
                throw new InvalidOperationException($"Generated {path} is empty, too large, or uses a capability outside the local static-app boundary.");
            }
        }

        return new WorkspaceFileBatch(expected.Select(path => new WorkspaceFileWrite($"{projectName}/{path}", byPath[path])).ToArray());
    }

    private static string? NormalizeGeneratedSourceName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var fileName = Path.GetFileName(path.Trim().Trim('`').Replace('\\', '/')).ToLowerInvariant();
        return fileName switch
        {
            "index.html" or "index.htm" => "index.html",
            "styles.css" or "style.css" => "styles.css",
            "app.js" or "script.js" or "main.js" => "app.js",
            _ => null
        };
    }

    private static bool ContainsForbiddenStaticWebCapability(string content) =>
        Regex.IsMatch(content, @"\b(fetch|XMLHttpRequest|WebSocket|EventSource|importScripts|navigator\.sendBeacon)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
        Regex.IsMatch(content, @"\bimport\s*(?:\(|[""']|[\s\S]{0,120}?\bfrom\s*[""'])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
        Regex.IsMatch(content, @"<\s*(iframe|object|embed)\b|\bhttps?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
        Regex.IsMatch(content, @"\b(?:src|href)\s*=\s*[""']\s*//|\burl\(\s*[""']?\s*//|[""']\s*//[a-z0-9][a-z0-9.-]*(?:/|[""'])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static IReadOnlyList<SimpleAppPlannedFile> DescribeFiles(WorkspaceFileBatch batch, IReadOnlyList<TargetState> targets) =>
        batch.Files!.Select((file, index) => new SimpleAppPlannedFile(
            file.Path,
            Path.GetFileName(file.Path) switch
            {
                "index.html" => "Semantic application page and accessible controls.",
                "styles.css" => "Small responsive visual system for the interface.",
                "app.js" => "Client-side interaction with local browser storage only.",
                _ => "Application file."
            },
            "create-or-replace",
            System.Text.Encoding.UTF8.GetByteCount(file.Content),
            Hash(file.Content),
            targets[index].BeforeSha256 is null ? "absent" : "present",
            targets[index].BeforeSha256,
            Diff(file.Path, targets[index].BeforeContent, file.Content))).ToArray();

    private IReadOnlyList<TargetState> CaptureTargets(WorkspaceFileBatch batch) => batch.Files!.Select(file => ReadTarget(file.Path)).ToArray();
    /// <summary>
    /// Captures bounded preview text and its hash from the same byte image after validating every ancestor.
    /// </summary>
    /// <param name="path">One fixed static-app target relative to this builder's workspace.</param>
    /// <returns>Absent state or text/hash from one read; oversized or concurrently growing targets fail before a proposal is stored.</returns>
    private TargetState ReadTarget(string path)
    {
        var fullPath = fileWriter.ResolvePreviewPath(path);
        if (!File.Exists(fullPath)) return new TargetState(path, null, null);
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > TextLimits.FileReadMaximumBytes)
            throw new InvalidOperationException("Existing app target exceeds the bounded preview read limit.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidOperationException("App target changed during preview. Create the preview again.");
        using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var content = reader.ReadToEnd();
        return new TargetState(path, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), content);
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string Diff(string path, string? before, string after)
    {
        const int maximum = 4096;
        var oldText = before is null ? string.Empty : before[..Math.Min(before.Length, maximum)];
        var newText = after[..Math.Min(after.Length, maximum)];
        return before is null ? $"--- /dev/null\n+++ b/{path}\n@@ new file @@\n+{newText}" : $"--- a/{path}\n+++ b/{path}\n@@ preview @@\n-{oldText}\n+{newText}";
    }

    private static string ValidateProjectName(string? projectName)
    {
        var candidate = TextLimits.Require(projectName, nameof(projectName), 48);
        if (!ProjectNamePattern.IsMatch(candidate) || candidate.Contains("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("projectName must be a lowercase kebab-case folder name, 1 through 48 characters, starting with a letter.", nameof(projectName));
        }

        return candidate;
    }

    private static string NormalizeAppType(string? appType) => string.IsNullOrWhiteSpace(appType)
        ? "checklist"
        : appType.Trim().ToLowerInvariant() switch
        {
            "checklist" => "checklist",
            "notes" => "notes",
            "landing" => "landing",
            "fishing-game" => "fishing-game",
            _ => throw new ArgumentException("appType must be checklist, notes, landing, or fishing-game.", nameof(appType))
        };

    private static string AppTypeLabel(string appType) => appType switch
    {
        "checklist" => "Checklist",
        "notes" => "Notes",
        "landing" => "Landing page",
        "fishing-game" => "Fishing game",
        _ => "Static web app"
    };

    private static string CreateTitle(string task)
    {
        var normalized = Regex.Replace(task, @"\s+", " ").Trim();
        var sentence = normalized.Split(['.', '!', '?', '\n'], 2)[0].Trim();
        return sentence.Length <= 64 ? sentence : $"{sentence[..61].TrimEnd()}…";
    }

    private void RemoveExpiredPlans()
    {
        var now = _clock.GetUtcNow();
        foreach (var plan in _plans)
        {
            if (plan.Value.Proposal.ExpiresAt <= now)
            {
                _plans.TryRemove(plan.Key, out _);
            }
        }
    }

    private sealed record StoredPlan(SimpleAppProposal Proposal, WorkspaceFileBatch Batch, IReadOnlyList<TargetState> Targets);
    private sealed record TargetState(string Path, string? BeforeSha256, string? BeforeContent);

    private static string BuildHtml(string title, string content) => $"""
        <!doctype html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <title>{title}</title>
          <link rel="stylesheet" href="styles.css">
        </head>
        <body>
          <main class="app-shell">
            <header class="app-header">
              <p class="eyebrow">Small Yuki · local static app</p>
              <h1>{title}</h1>
            </header>
            {content}
          </main>
          <script src="app.js"></script>
        </body>
        </html>
        """;

    private static string ChecklistMarkup(string title) => $"""
        <section class="panel" aria-labelledby="checklist-heading">
          <h2 id="checklist-heading">Мой список</h2>
          <form id="item-form" class="inline-form">
            <label class="sr-only" for="item-input">Новый пункт</label>
            <input id="item-input" name="item" maxlength="120" placeholder="Добавить пункт" required>
            <button type="submit">Добавить</button>
          </form>
          <ul id="item-list" class="item-list" aria-live="polite"></ul>
          <p id="empty-state" class="muted">Добавьте первый пункт для «{title}».</p>
        </section>
        """;

    private static string NotesMarkup(string title) => $"""
        <section class="panel" aria-labelledby="notes-heading">
          <h2 id="notes-heading">Заметка</h2>
          <label for="note">Текст заметки</label>
          <textarea id="note" rows="12" maxlength="12000" placeholder="Начните писать…"></textarea>
          <div class="status-row"><span id="save-status" class="muted">Сохраняется только в этом браузере.</span><button id="clear-note" type="button" class="secondary">Очистить</button></div>
          <p class="muted">Тема: {title}</p>
        </section>
        """;

    private static string LandingMarkup(string title) => $"""
        <section class="panel hero" aria-labelledby="landing-heading">
          <h2 id="landing-heading">{title}</h2>
          <p>Небольшая автономная страница с ясной структурой и одним действием.</p>
          <button id="primary-action" type="button">Начать</button>
          <p id="action-status" class="muted" aria-live="polite"></p>
        </section>
        """;

    private static string BuildJavaScript(string appType, string task, string projectName) => appType switch
    {
        "checklist" => $$"""
            (() => {
              const storageKey = "small-yuki-checklist";
              const form = document.querySelector("#item-form");
              const input = document.querySelector("#item-input");
              const list = document.querySelector("#item-list");
              const empty = document.querySelector("#empty-state");
              const read = () => JSON.parse(localStorage.getItem(storageKey) || "[]");
              const write = (items) => localStorage.setItem(storageKey, JSON.stringify(items));
              const render = () => {
                const items = read();
                list.replaceChildren();
                empty.hidden = items.length > 0;
                items.forEach((item, index) => {
                  const row = document.createElement("li");
                  const label = document.createElement("label");
                  const checkbox = document.createElement("input");
                  checkbox.type = "checkbox"; checkbox.checked = item.done;
                  checkbox.addEventListener("change", () => { items[index].done = checkbox.checked; write(items); });
                  label.append(checkbox, document.createTextNode(" " + item.text));
                  const remove = document.createElement("button");
                  remove.type = "button"; remove.className = "secondary"; remove.textContent = "Удалить";
                  remove.addEventListener("click", () => { items.splice(index, 1); write(items); render(); });
                  row.append(label, remove); list.append(row);
                });
              };
              form.addEventListener("submit", (event) => { event.preventDefault(); const text = input.value.trim(); if (!text) return; const items = read(); items.push({ text, done: false }); write(items); input.value = ""; render(); input.focus(); });
              render();
            })();
            """,
        "notes" => """
            (() => {
              const storageKey = "small-yuki-note";
              const note = document.querySelector("#note");
              const status = document.querySelector("#save-status");
              note.value = localStorage.getItem(storageKey) || "";
              note.addEventListener("input", () => { localStorage.setItem(storageKey, note.value); status.textContent = "Сохранено в браузере."; });
              document.querySelector("#clear-note").addEventListener("click", () => { note.value = ""; localStorage.removeItem(storageKey); status.textContent = "Заметка очищена."; note.focus(); });
            })();
            """,
        "landing" => $$"""
            (() => {
              const task = {{task}};
              const action = document.querySelector("#primary-action");
              const status = document.querySelector("#action-status");
              action.addEventListener("click", () => { status.textContent = "Готово: " + task; action.disabled = true; });
            })();
            """,
        "fishing-game" => FishingGameTemplate.JavaScript(projectName),
        _ => throw new InvalidOperationException("Unsupported simple app template.")
    };

    private const string Styles = """
        :root { color-scheme: light dark; font-family: Inter, ui-sans-serif, system-ui, sans-serif; background: #f6f7fb; color: #202633; }
        * { box-sizing: border-box; } body { margin: 0; } .app-shell { width: min(720px, calc(100% - 32px)); margin: 0 auto; padding: 56px 0; }
        .app-header { margin-bottom: 24px; } .eyebrow { margin: 0 0 8px; color: #5c6474; font-size: .85rem; font-weight: 700; letter-spacing: .05em; text-transform: uppercase; }
        h1, h2 { margin: 0; line-height: 1.15; } h2 { font-size: 1.25rem; } .panel { padding: 24px; border: 1px solid #dfe3ec; border-radius: 16px; background: #fff; box-shadow: 0 12px 32px rgb(26 35 58 / 8%); }
        .inline-form, .status-row { display: flex; gap: 10px; margin: 18px 0; } input, textarea, button { font: inherit; } input, textarea { width: 100%; border: 1px solid #bdc5d5; border-radius: 9px; padding: 10px 12px; background: #fff; color: #202633; }
        button { border: 0; border-radius: 9px; padding: 10px 14px; background: #405cf5; color: #fff; cursor: pointer; } button:disabled { opacity: .65; cursor: default; } .secondary { background: #e9ecf3; color: #303949; }
        .item-list { display: grid; gap: 10px; padding: 0; list-style: none; } .item-list li { display: flex; justify-content: space-between; align-items: center; gap: 16px; padding: 10px 0; border-bottom: 1px solid #edf0f5; }
        .item-list label { min-width: 0; overflow-wrap: anywhere; } .muted { color: #687387; } .sr-only { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0, 0, 0, 0); } [hidden] { display: none; }
        @media (max-width: 520px) { .app-shell { width: min(100% - 24px, 720px); padding: 28px 0; } .inline-form, .status-row { align-items: stretch; flex-direction: column; } }
        """;
}
