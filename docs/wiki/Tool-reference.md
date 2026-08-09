# Справочник MCP-инструментов

Инструменты принимают только явно переданные данные. Малой модели не выдаются shell, сеть, IDE-контекст или произвольное чтение файлов.

| Группа | Инструменты | Назначение |
| --- | --- | --- |
| Короткая обработка | `summarize_text`, `extract_items`, `enqueue_summary`, `get_queued_task` | Сводка, JSON-извлечение, фоновая сводка в рамках текущего MCP-процесса |
| Делегирование | `get_a2a_delegation_capabilities`, `run_schema_micro_skill`, `delegate_a2a_microtask`, `orchestrate_task` | Закрытые microtask и прозрачная роль-ориентированная декомпозиция |
| Сценарии | `list_task_scenarios`, `run_task_scenario`, `register_task_scenario` | Фиксированные многоэтапные рецепты; регистрация требует `approved: true` |
| Знания | `knowledge_search`, `remember_note`, `import_knowledge` | Локальный LanceDB; `remember_note` требует включённую policy записи, импорт — также per-call подтверждение |
| Workspace | `read_local_file`, `apply_workspace_files` | Чтение UTF-8 до 100 KB; подтверждённая запись 1–32 UTF-8 файлов |
| Простое приложение | `propose_simple_app`, `design_simple_app`, `apply_simple_app_plan` | Детерминированный preview и отдельное одноразовое подтверждение применения |
| Исходящий MCP | `approved_mcp_status`, `list_approved_mcp_tools`, `call_approved_mcp_tool` | Состояние, каталог и один подтверждённый вызов локального allowlisted сервера |
| Состояние | `read_yuki_configuration`, `small_yuki_health` | Безопасный срез конфигурации и локальная диагностика |

Явный вызов не всегда означает параметр `approved`. `approved: true` обязателен только для `register_task_scenario`, `import_knowledge`, `apply_workspace_files`, `apply_simple_app_plan` и `call_approved_mcp_tool`; это per-call подтверждение, а не глобальное разрешение. У `remember_note` нет такого параметра: он требует включённую локальную policy `MemoryWrite`. У `enqueue_summary` также нет `approved`: он создаёт временную задачу и требует policy суммаризации. Полные схемы параметров выдаёт MCP discovery. См. также [сценарии](Scenarios-and-delegation) и [исходящее MCP](Outbound-MCP).
