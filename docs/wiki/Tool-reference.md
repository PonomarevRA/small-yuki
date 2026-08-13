# Справочник MCP-инструментов

Инструменты принимают только явно переданные данные. Малой модели не выдаются shell, сеть, IDE-контекст или произвольное чтение файлов.

| Группа | Инструменты | Назначение |
| --- | --- | --- |
| Короткая обработка | `summarize_text`, `extract_items`, `enqueue_summary`, `get_queued_task` | Сводка, JSON-извлечение, фоновая сводка в рамках текущего MCP-процесса |
| Делегирование | `get_a2a_delegation_capabilities`, `run_schema_micro_skill`, `delegate_a2a_microtask`, `orchestrate_task` | Закрытые microtask и прозрачная роль-ориентированная декомпозиция |
| Сценарии и расширения | `list_task_scenarios`, `run_task_scenario`, `register_task_scenario`, `list_extensions`, `set_extension_enabled`, `ext__…` | Сценарии поставляются first-party TypeScript-расширением; host-bound `ext__…` tools появляются только после старта с включённым пакетом |
| Знания | `knowledge_search`, `remember_note`, `import_knowledge` | Локальный LanceDB; `remember_note` требует включённую policy записи, импорт — также per-call подтверждение |
| Workspace | `read_local_file`, `apply_workspace_files` | Чтение UTF-8 до 100 KB; подтверждённая запись 1–32 UTF-8 файлов |
| Простое приложение | `propose_simple_app`, `design_simple_app`, `apply_simple_app_plan` | Детерминированный preview и отдельное одноразовое подтверждение применения |
| Исходящий MCP | `approved_mcp_status`, `list_approved_mcp_tools`, `call_approved_mcp_tool` | Состояние, каталог и один подтверждённый вызов локального allowlisted сервера |
| Состояние | `read_yuki_configuration`, `small_yuki_health` | Безопасный срез конфигурации и локальная диагностика |

Явный вызов не всегда означает параметр `approved`. `approved: true` обязателен только для `register_task_scenario`, `import_knowledge`, `apply_workspace_files`, `apply_simple_app_plan` и `call_approved_mcp_tool`; это per-call подтверждение, а не глобальное разрешение. У `remember_note` нет такого параметра: он требует включённую локальную policy `MemoryWrite`. У `enqueue_summary` также нет `approved`: он создаёт временную задачу и требует policy суммаризации. Полные схемы параметров выдаёт MCP discovery. См. также [сценарии](Scenarios-and-delegation) и [исходящее MCP](Outbound-MCP).

`list_extensions` показывает только локально найденные и проверенные декларативные TypeScript packages. `set_extension_enabled` требует `approved: true`; он меняет лишь желаемое состояние и возвращает `restartRequired: true`. Фактический MCP-каталог меняется только после перезапуска процесса. Пакет не получает выполнение своего TypeScript-кода, shell, сеть, секреты или произвольные tool handlers: в версии v1 доступен только host-bound `task-scenario.run`.

Для `review_diff_checklist` в `run_schema_micro_skill` / `delegate_a2a_microtask` вызывающая сторона передаёт полный минимальный путь для проверяемого риска вместе с `source`, line range и `contextRole`: Yuki не читает репозиторий или diff. Обязательный fragment должен иметь непустые source/content и положительный валидный line range; режимы `concurrency` и `error-paths` при нехватке или усечении связанных fragments отвечают `insufficient_context` до model-call.

`minimal_evidence_review` — opt-in variant того же инструмента. Нужен `task.review.evidenceGraph` с `riskGates` и один semantic `contextRole` на каждый atomic fragment. Возвращаемый union: `findings`, `no_findings` либо `inconclusive`; последний может содержать host-issued opaque `continuation` лишь когда остаются chunks. Staged request передаёт модели не более 12 новых chunks и compact validated prior state/graph; максимум — 48 chunks в четырёх вызовах / 1280 output tokens. Continuation действует в текущем MCP-процессе не более пяти минут, одноразово MAC-защищён и связан с hashes task/options/invariants/full fragments; неверный, повторный, просроченный или несовпадающий token возвращает `inconclusive` без model-call. In-process cache хранит только валидированный state/graph/cursor, а token не содержит source/path/text.
