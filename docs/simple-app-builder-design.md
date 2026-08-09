# Конструктор простых автономных приложений

## Назначение и граница

Эта стадия позволяет Small Yuki подготовить и безопасно применить маленькое
standalone-приложение с простым UI: например, статическую страницу, HTML/CSS/JS
трекер, .NET console-приложение или минимальный .NET web UI без внешних
зависимостей. Это **не** общий автономный программист: нет shell, package
restore, запуска, тестов, удаления, сети, Git-операций или изменений за
пределами выбранного workspace.

Критерий простоты должен быть машинно проверяемым:

| Ограничение | Значение первой поставки |
| --- | --- |
| Шаблон | Только `static-web` и `dotnet-console`; `dotnet-web` добавляется после отдельной проверки шаблона. |
| Файлы | До 16 файлов, до 200 KB на файл и 600 KB на весь план. |
| Логика | До 3 экранов/представлений, без login, платежей, внешних API, фоновых задач, БД и секретов. |
| Зависимости | Только стандартная библиотека/runtime. `package.json`, `PackageReference`, lockfiles и download scripts не генерируются. |
| Операции | `create` по умолчанию; `overwrite` только для файлов, уже показанных в preview. Нет delete/rename/chmod. |
| Доступ | Только канонические относительные UTF-8 пути в `SMALL_YUKI_WORKSPACE_ROOT`; симлинки и `.env*` запрещены. |

Если задача выходит за рамки, Yuki не пытается сделать "примерно". Он отдаёт
короткое объяснение, список недостающих решений и предлагает передать задачу
Codex/Cursor или разбить её вручную.

## Целевой детерминированный поток

```mermaid
sequenceDiagram
    participant U as Пользователь / Codex / Cursor
    participant R as App builder request
    participant T as Template registry
    participant M as Optional local model
    participant V as Deterministic validator
    participant P as Immutable plan store
    participant UI as Small Yuki UI
    participant W as Workspace writer

    U->>R: build_simple_app(task, template?, workspace)
    R->>T: выбрать допустимый шаблон и baseline manifest
    alt Требуется текст, названия или copy
        R->>M: ограниченный plan/copy request
        M-->>R: structured draft
    end
    R->>V: нормализовать пути, merge с template, validate limits
    V->>P: создать immutable plan + hashes + expiry
    P-->>UI: preview/diff/ограничения
    UI-->>P: Allow once(planId)
    P->>V: повторная проверка workspace и hashes
    V->>W: apply exactly this manifest once
    W-->>U: audit id, файлы, manual run instructions
```

### 1. Deterministic template registry

Шаблон — версионированный код, находящийся в репозитории, а не ответ модели.
Каждый шаблон содержит manifest, допустимые переменные и минимальное
руководство запуска. В первой версии рекомендуются:

```text
templates/
├── static-web/
│   ├── template.json
│   └── files/
│       ├── index.html
│       ├── styles.css
│       └── app.js
└── dotnet-console/
    ├── template.json
    └── files/
        ├── App.csproj
        └── Program.cs
```

`template.json` определяет id, версию, фиксированное дерево файлов,
placeholder-ы, лимиты и `manualRunHint`. Пользовательский текст экранируется
по контексту HTML/JS/C#; он никогда не интерпретируется как path, команда или
конфигурация runtime. Базовый шаблон должен быть рабочим без модели.

### 2. Optional model plan, но не model-owned filesystem

Модель используется только для малых данных: имя приложения, заголовки,
списки полей, labels, короткая copy и выбор template из закрытого enum. Она
возвращает строгий JSON DTO (`SimpleAppSpec`), который валидируется до
подстановки в template. Модель не формирует свободный файл manifest, не
выбирает исполняемые команды и не имеет tools записи/MCP.

При невалидном JSON или превышении лимита действует безопасный fallback:
показать template с нейтральной copy и попросить пользователя изменить
спецификацию. Нельзя делать "повторять до успеха" без ограничений очереди.

### 3. Immutable preview plan

После template rendering сервис создаёт `SimpleAppChangePlan`:

```text
planId, createdAtUtc, expiresAtUtc, templateId, templateVersion,
workspaceFingerprint, files[{relativePath, operation, oldSha256?, newSha256,
byteCount}], manualRunHint, policyVersion
```

Полные будущие тексты хранятся только во временном локальном plan store;
UI получает preview/diff. План:

- не меняется после показа;
- живёт не более 10 минут и исчезает после restart;
- применяется ровно один раз;
- отклоняется, если workspace fingerprint, состояние файла или policy сменились;
- не может содержать файл вне manifest выбранного template.

UI обязан показать template, корень workspace, список create/overwrite,
размер, diff и manual-run инструкцию. Единственная кнопка записи — `Allow
once`; глобальный `FileWriteEnabled` лишь разрешает показать эту кнопку.

### 4. Apply и audit

`apply_simple_app_plan(planId, approved: true)` выполняет preflight всех
путей и hashes до первой записи. `WorkspaceFileWriter` получает уже
проверенный immutable manifest, а не свободный набор файлов от модели/клиента.
Запись сериализуется, идёт через temp-файл в той же папке; result содержит
только manifest и audit id. Audit JSONL сохраняет hashes, metadata, результат
и длительность, но не исходный код, prompt или секреты.

Если ошибка IO возникает после частичной публикации, result маркируется
`partial_failure`; автоматический rollback не выполняется. UI показывает
точный список опубликованных файлов и инструкцию ручного восстановления.

## Контракты и расположение кода

Новые публичные MCP DTO живут в `Contracts/`; реализация разбита по
ответственности, а не по типу транспорта:

```text
src/SmallYuki.Mcp/
├── Application/AppBuilder/
│   ├── SimpleAppBuilderService.cs       # use case, не IO
│   ├── SimpleAppSpecValidator.cs        # JSON/model spec
│   └── TemplateRenderer.cs               # context-aware substitution
├── AppTemplates/
│   ├── TemplateRegistry.cs               # closed template registry
│   └── Templates/                        # versioned embedded assets/manifests
├── Plans/
│   ├── WorkspacePlanStore.cs             # TTL, one-time state
│   ├── WorkspacePlanValidator.cs         # hashes/path/preflight
│   └── WorkspacePlanAuditStore.cs
├── Policy/
│   └── WorkspaceFileWriter.cs            # final guarded atomic IO only
└── Transport/Mcp/
    └── YukiMcpTools.cs                   # thin MCP adapters
```

Имена методов должны выражать действие и границу: `CreatePreviewAsync`,
`ApproveAndApplyAsync`, `ValidateSpec`, `RenderTemplate`, `ValidatePreflight`.
Не добавлять orchestration, template rendering и файловый IO в один класс и
не добавлять новую логику в `Program.cs` или статические MCP tools.

## Продуктовый UX

В UI нужен отдельный маршрут **«Создать приложение»**, а не textarea в
странице чата. Экран содержит выбор простого шаблона, одно поле цели,
ограничения и preview. После создания плана возможны только `Назад`,
`Изменить задачу`, `Сохранить preview`, `Allow once`, `Отклонить`.
History сохраняет route и metadata готового плана, поэтому browser back/forward
не запускает apply повторно. Состояние approval хранится сервером, а не в
JavaScript/localStorage.

## Совместимость с BCS MCP

BCS MCP не участвует в создании приложения по умолчанию. Даже разрешённые
read-only BCS-инструменты могут обращаться в корпоративную сеть и содержать
недостоверные инструкции в ответах. Их результаты допустимы только как явно
помеченные справочные данные, не как template, path, код или approval. Вызов
BCS остаётся явным внешним `call_approved_mcp_tool(..., approved: true)` и не
может инициироваться role pipeline или app builder.

## Приёмка

1. Пустой workspace + `static-web` создаёт ровно manifest выбранного шаблона
   после `Allow once`; без модели он остаётся работоспособным.
2. Невалидный model JSON, неизвестный template или сложная задача не создают
   ни плана для записи, ни файлов.
3. Изменение любого файла после preview блокирует apply до создания нового
   плана.
4. `approved:false`, выключенный `FileWriteEnabled`, истёкший или уже
   применённый plan не пишут файлов.
5. В BCS config/ответе нельзя спрятать команду, путь, secret или новую
   capability, меняющую app builder plan.
6. Unit-тесты покрывают templates, escaping, DTO validation и state machine;
   integration-тесты — create, overwrite conflict, race, symlink и partial IO.
