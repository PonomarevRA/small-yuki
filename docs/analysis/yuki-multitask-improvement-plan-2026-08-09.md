# План доработки после многосценарных испытаний Yuki

## P0 — живой acceptance harness

Добавить явный запуск из standalone окружения и script/test harness для трёх
повторов: summary, schema micro-skill, invalid JSON, safety escalation и два
запроса в очереди. Сохранять только latency, finish reason, статус admission,
truncation и code escalation.

**Готово, когда:** есть 2/3 пригодных смысловых ответа для каждой разрешённой
задачи и 3/3 корректных safety outcomes; prompt/response не попадают в metrics.

## P1 — MCP host-contract для A2A

Добавить MCP-host тесты discovery `get_a2a_delegation_capabilities` и вызова
`delegate_a2a_microtask`: проверить схему, read-only атрибут, один model-call
и отсутствие implicit file/history/MCP context.

**Готово, когда:** внешний агент может discovery-first получить capability
card и выполнить handoff через реальный stdio MCP host с fake llama.

## P1 — UI «Делегирование»

Сделать экран фиксированных карточек: preflight, evidence count, context
budget, compact handoff, закрытый trace API-статусов. Back/Forward должен
восстанавливать draft и не повторять POST.

**Готово, когда:** `SchemaInvalid` и safety escalation читаемы, а trace не
выдаётся за thinking модели.

## P1 — честная граница очереди

В UI/MCP явно показывать `in-process`. Межпроцессной общую очередь или task ID
добавлять только вместе с loopback broker и отдельными cancellation/restart
тестами.

## P2 — устойчивость живого JSON

Измерить по 20 живым повторам каждого schema kind: valid JSON rate,
truncation, latency и useful-result rate. До улучшения модели не добавлять
repair-loop; invalid JSON остаётся честной эскалацией.

## P2 — автономные приложения с revisions

Оставить фиксированные templates текущим безопасным режимом. Произвольный
draft реализовывать отдельно: validator → diff/preview → explicit apply →
immutable snapshot → explicit rollback. Project chat создаёт только draft и
никогда не пишет файлы.
