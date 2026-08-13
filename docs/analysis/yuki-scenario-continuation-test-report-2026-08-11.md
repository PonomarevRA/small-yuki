# Проверка продолжений сценариев Yuki — 2026-08-11

## Цель и граница проверки

Проверяется серверный путь для простого сообщения `Составь план реализации игры рыбалка`.
Selector должен выбрать встроенный `plan` автоматически, а при `finish_reason=length` Yuki должна запросить ограниченное локальное продолжение вместо выдачи прежнего сообщения о том, что полного продолжения нет.

Все проверки ниже используют детерминированные fixture-completer'ы. Они доказывают число вызовов, границы отмены и контракт результата; они **не** являются проверкой семантического качества установленной локальной модели. Файловый workspace, shell, сеть, внешний MCP и AGM в этих fixture-проходах не используются.

## Baseline до исправления

| Проверка | Результат | Доказательство |
| --- | --- | --- |
| Уже существующие сценарные регрессии | 30/30 passed | `dotnet test ... --filter "FullyQualifiedName~TaskScenario" --no-restore` |
| Маршрут фразы про план игры | `Automatic / plan` | `TaskScenarioSelector.AutoKeywords` и selector fixtures |
| Реакция scenario runner на `length` | Ранняя остановка после первой неполной стадии | `TaskScenarioRunner.RunAsync`: `stage.IsTruncated` устанавливает `StoppedEarly` и делает `break` |
| Сообщение UI при `length` | Утверждает, что продолжение не сохранено | `wwwroot/assets/app.js`, `appendResponseTruncation` |

Следовательно, исходные зелёные тесты не покрывали заявленный пользовательский сценарий: обычная оркестрация уже умеет bounded continuation, но автоматически выбранный сценарий `plan` — нет.

## План трёх итераций

| Итерация | Fixture-проверки | Критерий приёмки |
| --- | --- | --- |
| 1. Продолжение плана | Автовыбор `plan`; первая стадия `length`, затем `stop`; объединённый артефакт передаётся только в следующую допустимую стадию. | Нет раннего `StoppedEarly`, нет ложного `length`, continuation видим в metadata. |
| 2. Ограничения и ошибки | Лимит 0 и 1, исчерпание лимита, `stage-timeout`, иной incomplete finish reason и внешняя отмена. | Продолжается только `length`; не более host-configured лимита; timeout/ошибка/отмена не получают retry или следующую стадию. |
| 3. Чат и UI | Один history record на ответ из нескольких частей; статическая проверка UI и контракта truncation. | Нет устаревшего обещания «полное продолжение не сохранено» для ещё доступного continuation; после исчерпания лимита отображается точный факт. |

Результаты каждой итерации будут добавлены после реализации и запуска fixture-тестов.

## Результаты итераций

### Итерация 1 — продолжение `plan`

Первый запуск новой реализации обнаружил две устаревшие negative-fixture: они ожидали остановку для любого `finish_reason=length`, хотя теперь default profile вправе продолжить такой ответ. Это не был сбой runtime: scripted fixture не имела второй заготовки и завершилась `Queue empty`.

Исправление ограничено тестовым контрактом: прежние negative cases явно используют `MaximumResponseContinuations=0`; добавлены положительные проверки continuation и исчерпания лимита. Точная фраза пользователя добавлена в selector suite и выбирает `Automatic / plan`. Runner fixture для этого `plan` получает один fragment с `length`, один code-owned continuation с `stop`, затем допустимые scenario/review стадии.

| Проверка | Результат |
| --- | --- |
| Объединение первого фрагмента и continuation | Финальный stage не truncated; `ContinuationsUsed=1`; следующий stage получает только объединённый артефакт. |
| Граница continuation payload | Передаётся только task и bounded tail предыдущего stage (не более 2400 символов); continuation использует fixed prompt. |
| Профильный прогон | **35/35 passed**: `dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj --filter "FullyQualifiedName~TaskScenario" --no-restore` |

### Итерация 2 — лимиты и прерывания

| Случай | Фактический результат | Доказательство |
| --- | --- | --- |
| Лимит 0 | `length` не получает continuation; один неполный stage, без последующей стадии/review. | `Truncated_stage_stops_without_a_repair_or_later_stage` |
| Лимит 1 и два `length` | Ровно один continuation; остановка, `ContinuationLimitReached=true`, следующая stage не запускается. | `Length_limited_stage_stops_when_its_continuation_budget_is_exhausted` |
| Неполный ответ с `content-filter` | Нет continuation даже при лимите 3. | `Non_length_incomplete_stage_never_starts_a_continuation` |
| Тайм-аут, включая некооперативную fixture-модель | Один `stage-timeout`, нет later stage/review. | `Stage_timeout_returns_an_explicit_incomplete_artifact_without_later_stage_or_review`, `Stage_timeout_is_hard_when_the_model_ignores_the_cancellation_token` |
| Отмена вызывающей стороны | Пробрасывается как cancellation, не превращается в timeout или retry. | `Caller_cancellation_is_not_rewritten_as_a_stage_timeout`, `Caller_cancellation_propagates_when_the_model_ignores_the_cancellation_token` |

Continuation запускается только на `IsTruncated && finish_reason=length`, максимум `0..4` раз на один stage, не считается сценарием или corrective review и не добавляет прав на файлы, shell, сеть, MCP либо память.

### Итерация 3 — chat, UI и release gate

`Completed_plan_with_a_continuation_is_saved_as_one_complete_chat_history_entry` подтверждает настоящий chat-service маршрут: selector выбирает `plan`, fixture выполняет 5 model calls (первая стадия + continuation + остальные bounded stages), а `InteractionHistoryStore` содержит ровно одну завершённую запись без truncation metadata.

Статический UI-контракт больше не содержит ложного сообщения «Полное продолжение этого ответа не сохранено». Если continuation budget действительно исчерпан, server создаёт `ResponseTruncation` c `ContinuationLimitReached=true` и точным сообщением о всех разрешённых продолжениях; восстановленный ответ не помечается truncated.

Команды release gate:

```text
dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj --no-restore
# 215 passed

dotnet build src/SmallYuki.Control/SmallYuki.Control.csproj --no-restore
dotnet build src/SmallYuki.Acp/SmallYuki.Acp.csproj --no-restore
# обе сборки: 0 warnings, 0 errors

node --check src/SmallYuki.Control/wwwroot/assets/app.js
git diff --check
```

Все команды завершились успешно. Полный тестовый проект при одном из focused прогонов выводил существующее nullable-warning из `ApprovedMcpClientContractTests.cs`; финальные Control и ACP build выполнены без предупреждений. Живой локальный model smoke-test в эту проверку не входил.

## Общая сборка фрагментов и typed completion metadata — 2026-08-13

Проверена единая host-owned сборка bounded-ответов для обычного чата, automatic scenario и project chat. Она продолжает только `IsTruncated=true` вместе с точным `finish_reason=length`; `content-filter`, timeout и caller cancellation не получают retry. Фрагменты соединяются только по точному suffix/prefix overlap; повтор без нового текста завершает ответ со статусом `interrupted`, без дублирования и без следующего model-call.

| Проверка | Результат |
| --- | --- |
| `CompletionAssemblerTests` | Exact overlap, cap-partial, non-length interruption и no-progress: 4/4. |
| Scenario + orchestration + projects + local runtime | 90/90 focused. Сценарий «Составь план реализации игры рыбалка» остаётся automatic `plan`; завершённый multi-part ответ создаёт одну history/project exchange запись. |
| Project persistence | Assistant message сохраняет `FinishReason`, typed `CompletionMetadata`, cap/no-progress и server-owned сообщение; UI не выводит придуманное клиентом объяснение. |
| UI | `node --check` успешен; obsolete тексты «Полного продолжения на сервере нет» и «Полное продолжение этого ответа не сохранено» отсутствуют. Transcript controller сохраняет позицию чтения при refresh и следует за новым сообщением только через явный `followLatest`. |
| Полный release gate | 268 passed, 1 explicitly marked live-model smoke skipped; MCP, Control и ACP собраны с 0 warnings / 0 errors; `git diff --check` успешен. |

Проверка была fixture-based: она не утверждает семантическое качество конкретной установленной модели и не вызывала внешний MCP, shell или AGM. Продолжения остаются host-controlled, не расширяют права на filesystem, network, MCP или память.
