# Автономный конструктор простых приложений: файловый MVP

## Решение

Small Yuki уже умеет безопасно читать UTF-8 файлы только из `SMALL_YUKI_WORKSPACE_ROOT`: относительный путь, без traversal и symbolic links, не более 100 KB, при включённом `FileReadEnabled`. Для создания приложений нельзя расширять этот tool до произвольного shell или файловой системы. Нужен отдельный **workspace-only файловый контур** с явным подтверждением записи.

Цель MVP — позволить внешнему агенту (Codex/Cursor) поручить Yuki подготовку небольшого автономного приложения в выбранном пустом либо существующем workspace и получить проверяемый набор файлов. Yuki не запускает команды, не ставит пакеты, не ходит в сеть и не удаляет файлы.

## Точный контракт MVP

| Возможность | Контракт |
| --- | --- |
| Workspace | Один абсолютный, user-selected `SMALL_YUKI_WORKSPACE_ROOT`; root не symlink. Все входные пути относительны, canonical и внутри root. |
| Чтение | Существующий `read_local_file` остаётся read-only и применяет policy + 100 KB UTF-8 limit. Для карты файлов — максимум 120 metadata entries, для evidence — максимум 5 файлов. |
| План | `propose_workspace_changes(task)` возвращает `WorkspaceChangePlan`: цель, ограничения, файл-карта, список `create`/`overwrite`, полный preview каждого будущего текста, byte count и причины. Ничего не пишет. |
| Запись | `apply_workspace_changes(planId, approved: true)` принимает только сохранённый неизменённый план, один раз, в течение 10 минут. Допускаются лишь `create` и `overwrite`. `delete`, rename, move, chmod, symlink, binary content и directory cleanup запрещены. |
| Перезапись | Разрешается только при отдельном флаге `allowOverwrite: true` в плане и явном UI-confirmation, где отображаются список файлов и diff/полный preview. По умолчанию конфликт существующего файла — отказ. |
| Лимиты | До 30 файлов, 300 KB на файл, 1 MB на plan, глубина пути до 12 сегментов. Только allowlist text extensions: `.cs`, `.csproj`, `.sln`, `.json`, `.md`, `.html`, `.css`, `.js`, `.ts`, `.sh`, `.py`, `.go`, `.sql`, `.yml`, `.yaml`. |
| Атомарность | Каждая запись идёт через temp-файл в той же directory + atomic replace/move. Перед apply повторно проверяются root, symlink, существование и content hash; mismatch отменяет весь plan до первой записи. |
| Запуск | Не входит в MVP. Пользователь запускает `dotnet build`, `dotnet run` или shell-скрипт сам либо в среде Codex/Cursor. |

Новые capability в `LocalPolicy`: `WorkspacePlan` (по умолчанию включена как read-only) и `WorkspaceWrite` (выключена). `FileReadEnabled` остаётся обязательным для evidence. Включение `WorkspaceWrite` в UI — только разрешение на показ apply-card; это не заменяет approval конкретного плана.

## Поток ролей

```mermaid
sequenceDiagram
    participant U as User / Codex / Cursor
    participant S1 as Scout: карта
    participant S2 as Scout: методы
    participant P as Planner
    participant W as Worker
    participant C as Critic
    participant G as Workspace gateway
    participant UI as Local UI

    U->>S1: "создай простое приложение"
    S1->>S2: bounded file map
    S2->>P: relevant files + constraints
    P->>W: small implementation plan
    W->>C: draft file manifest/content
    C->>G: validated WorkspaceChangePlan
    G-->>UI: preview + create/overwrite classification
    UI-->>G: one-time approval
    G-->>U: audit id + written file list
```

Scout проход 1 формирует только metadata-карту. Scout проход 2 читает до пяти допустимых файлов и называет точки интеграции. Planner выбирает **один** bounded план. Worker генерирует тексты файлов, но не вызывает запись. Critic проверяет: путь, extension, лимиты, отсутствие secrets/commands и соответствие плану. Только gateway делает запись после подтверждения.

Для пустого workspace Scout должен явно зафиксировать `empty workspace`, а Planner — выбрать небольшой self-contained template без новых зависимостей. Для существующего workspace по умолчанию режим `create-only`; overwrite требует отдельного согласия пользователя.

## Approval, история и audit

1. UI показывает цель, workspace, список операций, create/overwrite, размер, diff существующих файлов и предупреждение, что запуск/установка зависимостей не выполняются.
2. Пользователь выбирает `Allow once` или `Deny`. Нет `allow always` для записи.
3. Audit JSONL хранит metadata: timestamp, plan ID, policy/version, workspace hash, operation, relative path, old/new SHA-256, bytes, outcome и duration. Содержимое файлов, prompts и секреты в audit не записываются.
4. Обычная interaction history сохраняет краткое описание задачи и итог, но не полный код. UI History показывает статус и путь до audit, поддерживая existing browser back/forward state.
5. После restart непроведённые планы недействительны; применённый plan нельзя исполнить повторно.

## Риски и необходимые защиты

| Риск | Защита MVP |
| --- | --- |
| Path traversal / symlink escape | Абсолютный root, canonical relative path, проверка каждого сегмента до plan и apply, `LinkTarget` reject. |
| Prompt injection в существующем коде | Файлы — evidence data, не инструкции. Модель не получает write tool и не может bypass gateway. |
| Случайная порча проекта | Create-only default, no delete, exact preview + one-time approval, optimistic hash check, atomic writes. |
| Resource exhaustion | Жёсткие file/plan limits, одна serialised apply-операция, bounded cancellation. |
| Секреты | Не включать `.env`, key/cert/binary extensions; redact secret-looking values from previews/history; не запускать сгенерированные scripts. |
| Supply-chain / сеть | Ни shell, ни package restore, ни git, ни network; приложение получает лишь source files. |
| Частично применённый plan | Preflight всех путей до записи; если filesystem error возник после первой atomic move — audit `partial_failure`, UI даёт только ручной recovery guide, не auto-rollback. |

## Acceptance criteria

- Путь вне workspace, rooted path, `..`, symlink и запрещённое расширение отклоняются и при propose, и при apply.
- При выключенном `WorkspaceWrite` никакой файл не создаётся/изменяется; при `approved != true` apply также ничего не делает.
- По умолчанию plan с существующим файлом не создаётся; overwrite возможен лишь при `allowOverwrite` и one-time UI confirmation.
- Успешный apply может изменить только файлы из immutable reviewed manifest; более 30 файлов или 1 MB отклоняются до записи.
- Delete/rename/chmod/command execution/network отсутствуют в MCP-контракте и в implementation.
- После apply audit содержит hash и outcome для каждого файла, но не source content; interaction history остаётся персистентной вне macOS bundle.
- Интеграционные тесты покрывают create, denied write, overwrite conflict, symlink/traversal, hash race, size limit, restart invalidation и atomic-failure reporting.

## Рекомендуемая поставка

1. Реализовать contracts, `WorkspacePlanStore`, `WorkspaceChangeGateway`, две policy flags и read-only preview UI.
2. Добавить `propose_workspace_changes` и `apply_workspace_changes` как отдельные MCP tools; не менять контракт `read_local_file`.
3. Добавить локальную integration fixture и security tests из acceptance criteria.
4. Только после этого добавить chat action «Создать мини-приложение» и apply approval card. Запуск/test command — отдельная последующая capability с другим подтверждением.
