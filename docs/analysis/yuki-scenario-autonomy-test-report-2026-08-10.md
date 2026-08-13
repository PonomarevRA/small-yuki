# Проверка сценариев и ограниченной автономности Yuki — 2026-08-10

> Исторический отчёт. Упоминания BCS ниже относятся к удалённому маршруту и его прежним тестам; в актуальном Small Yuki BCS не является сценарием, маршрутом или UI-функцией. Реализация перенесена в отдельный `small-yuki-bcs-extension`.

## Цель и методика

Проверена детерминированная маршрутизация пользовательского текста и ограниченное последовательное выполнение сценариев. Проверка **не использовала живую модель, файловый workspace, shell-инструменты Yuki или внешние MCP-серверы**: модель заменена scripted/recording fixture в unit-тестах. Поэтому результаты воспроизводимы и не являются заявлением о качестве конкретной локальной модели.

Команды:

```text
dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj --filter "FullyQualifiedName~TaskScenario"
# 24 passed

dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj
# 182 passed

dotnet build src/SmallYuki.Control/SmallYuki.Control.csproj --no-restore
dotnet build src/SmallYuki.Acp/SmallYuki.Acp.csproj --no-restore
node --check src/SmallYuki.Control/wwwroot/assets/app.js
git diff --check
```

Обе сборки завершились без предупреждений и ошибок; статические проверки завершились успешно.

## Матрица маршрутизации

| Вход / режим | Ожидаемый маршрут | Фактический результат | Доказательство |
|---|---|---|---|
| `@bcs: review …` | BCS, выше сценария | BCS | `Explicit_Bcs_marker_has_precedence_over_a_builtin_keyword` |
| Project chat + `PrepareFileUpdate=true` + `/review …` | предпросмотр файлов, выше slash | `ProjectFileUpdate` | `Explicit_project_update_has_precedence_over_a_manual_scenario` |
| `/review …`, `/scenario summarize …` | ручной built-in, команда удалена из task | `Manual`; task без префикса | `Manual_command_is_stripped_before_it_becomes_the_scenario_task` |
| RU/EN: «проверь код», `summarize`, «проанализируй», `roadmap` | один соответствующий built-in | `Automatic` | `Unique_Russian_or_English_builtin_keyword_selects_the_matching_scenario` |
| `review and summarize …` | orchestration (неоднозначно) | `Orchestration` | selector regression |
| без ключевого слова | orchestration | `Orchestration` | selector regression |
| имя custom `release-check` в обычном тексте | не auto | `Orchestration` | selector regression |
| `/unknown …`, `/review` без тела | отклонить до model call | `ArgumentException` | `Invalid_manual_command_rejects_before_any_scenario_can_run` |

Сценарии, добавленные через MCP, остаются доступны только через явный `run_task_scenario`; selector намеренно не читает каталог и не выбирает custom-сценарии автоматически.

## Автономный проход и профиль модели

| Профиль / пример | Плановые стадии и токены | Фактический результат |
|---|---|---|
| `small`, built-in `analyze` (3 стадии) | 3 × 220 + ровно 1 corrective review (есть 1 слот) | 4 model calls × 220, `CorrectiveIterations=1`, финальная review помечена corrective |
| `small`, custom из 4 стадий | 4 × 220, без свободного слота | 4 model calls, `CorrectiveIterations=0` |
| `small`, первая стадия truncation | остановка без последующих стадий/repair | 1 call, `StoppedEarly=true`, `CorrectiveIterations=0` |
| fixture model throws | проброс контролируемой ошибки, без последующей стадии | 1 call, `InvalidOperationException` |
| custom из 5 стадий на `small` | отклонить до generation | model fixture не вызвана |

`medium` и `large` имеют максимум 5 стадий с бюджетом 320 и 480 токенов на стадию соответственно; та же логика допускает только один corrective review и только при свободном профильно-ограниченном слоте. Все входные task/input/snippets остаются ограничены контрактом runner; предыдущий артефакт ограничивается 2400 символами.

## MCP, A2A, UI и история

- `select_task_scenario` объявлен read-only. Прямой contract test подтверждает, что он возвращает тот же `Manual` результат и не принимает model dependency.
- A2A card содержит `task-scenario-selection → select_task_scenario` с видами `manual` и `automatic`; custom-id в ней не рекламируется.
- Selector — статический код без файлового, сетевого, MCP или model I/O; static scan это подтвердил.
- Chat и Project chat передают результат selector в ответ. UI отображает «сценарий вручную», «сценарий автоматически», BCS или предпросмотр файлов; `node --check` прошёл.
- `TaskScenarioChatService` пишет один history entry после завершённого bounded run. Сам scenario runner не пишет историю.

## Итерация по результату ревью

| Наблюдение | Ограниченное исправление | Регрессия |
|---|---|---|
| Первый QA-запуск не компилировался: `StartsWith('/', StringComparison.Ordinal)` передавал `char` в overload со `StringComparison`. | Заменено на `StartsWith("/", StringComparison.Ordinal)`; поведение selector не расширялось. | 24/24 профильных и 182/182 полных тестов прошли; Control и ACP собраны. |

## Вывод и известные ограничения

Yuki теперь автономно выбирает только однозначный встроенный маршрут и выполняет короткую последовательность, адаптированную к профилю модели. Она не получает автономного доступа к файловой системе, внешнему MCP, сети или shell: запись файлов остаётся отдельным preview/apply-потоком с подтверждением, а external MCP — отдельным явно одобренным вызовом. Неоднозначный запрос не угадывается и возвращается в существующий orchestration path; truncated output и ошибка не вызывают неограниченных retries.

Остаточный риск: unit-fixtures подтверждают границы и число вызовов, но не семантическое качество конкретной установленной модели. Для release с иной моделью нужен отдельный ручной smoke-прогон на representative RU/EN запросах.

## Итерация после замечаний критика

Проверка 2026-08-10 после доработки добавила следующие факты:

| Проверка | Результат | Доказательство |
|---|---|---|
| Stage timeout | Один incomplete-артефакт с `stage-timeout`; нет следующей стадии и corrective review | `Stage_timeout_returns_an_explicit_incomplete_artifact_without_later_stage_or_review` |
| Внешняя отмена | Не подменяется ложным `stage-timeout` | `Caller_cancellation_is_not_rewritten_as_a_stage_timeout` |
| Проектный source | Три статических файла читаются только после выбора built-in scenario; обычный project-chat идёт непосредственно в orchestration без `ReadRevisionSourceAsync` | Проверка веток `ProjectEndpointMapping`; `Revision_source_reads_only_the_registered_three_static_files` |
| Неудачный проектный turn | До успешного маршрута/model work нет `AppendExchangeAsync`; невалидный exchange оставляет project chat пустым | `Failed_exchange_validation_leaves_the_project_chat_unchanged` |
| Успешный turn | User и assistant сохраняются одной операцией, в заданном порядке и с truncation metadata | `Completed_project_chat_turn_is_persisted_as_an_ordered_pair` |

Целевой запуск `TaskScenario` + `ProjectWorkspaceServiceTests`: **31/31 passed**. В первом полном запуске проявился несвязанный с данным изменением failure в `Workspace_attachment_uses_an_opaque_signed_token_and_rechecks_file_policy`: изменение последнего Base64URL-символа `A → B` могло декодироваться в те же байты из-за unused padding-битов. Исправление требует также canonical textual encoding signature и сравнивает её в constant time. После него attachment-регрессия: **3/3 passed**, повторный полный release-gate: **186/186 passed**. Control и ACP повторно собраны без предупреждений; `node --check` и `git diff --check` также прошли.

## Повторная сценарная регрессия: явный BCS и ограниченное завершение

Проверка выполнена только на детерминированных unit-fixtures; живую модель, workspace Yuki, shell и внешний MCP она не запускала. Каждая итерация использовала:

```text
dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj \
  --filter "FullyQualifiedName~BcsChatQueryTests|FullyQualifiedName~TaskScenarioSelectorTests|FullyQualifiedName~TaskScenarioAutonomyTests" \
  --no-restore
```

| Итерация | Результат | Доказательство и вывод |
|---|---|---|
| 1 — baseline | 27/27 passed | До новых отрицательных BCS-регрессий текущая матрица selector/runner была зелёной. |
| 2 — новые регрессии | 5/38 failed | Любое упоминание `BCS` или `bcs-mcp-gateway` ошибочно считалось внешним вызовом; `Проверь BCS-интеграцию в этом коде` выбирал `Bcs` вместо обычного локального маршрута. |
| 3 — parser-only исправление | 38/38 passed | Разрешены только `@bcs:`, ведущие `bcs:`/`bcs-mcp:`, `через bcs-mcp` и `в BCS:`. Обычное упоминание BCS не запускает внешний поиск. |

Дополнительная fixture `Truncated_prompt_like_output_is_explicitly_incomplete_and_never_drives_another_stage` передаёт обрезанный ответ, похожий на инструкцию. Она подтверждает один model call, `IsTruncated=true`, `StoppedEarly=true`, ноль corrective-итераций и отсутствие следующей стадии. Это проверяет границу исполнения, а не семантическое качество модели.

Для фразы `Проверь BCS-интеграцию в этом коде` итоговый маршрут — `Orchestration`: текущий безопасный auto-contract содержит точный ключ `проверь код`, но не широкий глагол `проверь`. Alias намеренно не расширялся, чтобы не менять поведение неоднозначных запросов. Полный регрессионный прогон после третьей итерации: **198/198 passed**.

## Корректирующая итерация критика: некооперативный completer

Критический review выявил, что cancellation-token сам по себе не ограничивает ожидание реализации модели, которая его игнорирует. Runner теперь применяет жёсткое асинхронное ожидание этапа с тем же `RequestTimeoutSeconds`: по его истечении возвращается безопасный неполный этап `stage-timeout`; следующие и corrective-этапы не запускаются. Внешняя отмена вызывающего по-прежнему пробрасывается, а не маскируется под timeout.

Проверка с fixture completer, намеренно игнорирующим cancellation token, прошла: **40/40 focused tests passed**. `Stage_timeout_is_hard_when_the_model_ignores_the_cancellation_token` подтверждает один вызов, один неполный `stage-timeout` и отсутствие следующего/review-вызова; `Caller_cancellation_propagates_when_the_model_ignores_the_cancellation_token` сохраняет семантику внешней отмены. Полный набор после исправления: **210/210 passed**; Control и ACP собраны без предупреждений и ошибок; `node --check` и `git diff --check` прошли.

Ограничение среды .NET остаётся явным: отменённую некооперативную задачу нельзя принудительно завершить внутри её реализации. Yuki перестаёт её ожидать, не читает поздний результат и не выполняет последующих этапов; это ограничение времени ожидания и автономности runner, а не утверждение о принудительной остановке модели.
