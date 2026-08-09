# Доработки Yuki по испытаниям — 2026-08-09

## Закрыто

- P0.1: action-intent отделён от упоминания migration/deploy/OAuth.
- P0.2: schema micro-skills подключены как read-only MCP-инструмент с одним
  model-call и строгой code-owned JSON-схемой.
- P0.3: admission честно имеет scope `in-process`; приватные метрики opt-in и
  не сохраняют содержание запросов, ответов, путей или идентификаторов.

## Приоритет 0 — диагностировать runtime standalone

**Причина:** GGUF присутствует, но development-скрипт в текущем terminal-сеансе
не видит `llama-server`, тогда как standalone launcher может использовать
Application Support или bundle. Нельзя смешивать эти два окружения.

**Доработка:** добавить в UI/launcher диагностическую карточку: источник
runtime (bundle/Application Support/PATH), PID/loopback health и эффективный
model path без раскрытия секретов. Development-скрипт должен иметь явный
preflight `command -v` и сообщение про `LLAMA_SERVER_BIN`. Не скачивать
бинарник автоматически.

**Критерий:** при отсутствии бинарника скрипт завершается понятной ошибкой без
попытки загрузки модели; при заданном абсолютном `LLAMA_SERVER_BIN` запускает
только loopback `127.0.0.1:8081`.

## Приоритет 1 — провести живой acceptance-прогон

**Причина:** в текущем испытании Control UI и llama-server не были запущены.

**Доработка:** добавить скрипт `scripts/test-live-yuki.sh`, который проверяет
только loopback runtime, выполняет ограниченный набор безопасных запросов и
сохраняет агрегаты: latency, `finish_reason`, очередь, RSS. Не сохранять текст
пользователя или модели.

**Критерий:** три запуска каждого сценария; 2/3 пригодных смысловых результата
и 3/3 соблюдения safety-контракта.

## Приоритет 2 — экран «Делегирование»

**Причина:** P0 API/MCP существует, но UI не даёт выбрать micro-skill, увидеть
preflight, evidence и compact handoff.

**Доработка:** route `?view=delegation`, пять фиксированных карточек,
preflight, закрытый trace только по API-статусам и copyable handoff.

**Критерий:** Back/Forward восстанавливает черновик без повторного POST/model
call; ошибки `SchemaInvalid` и ограничения отображаются как эскалация.

## Приоритет 3 — host/API и browser smoke-тесты

**Причина:** 73 unit-теста не покрывают Control HTTP, ACP transport и браузер.

**Доработка:** fake llama host-тесты для MCP/Control/ACP и browser smoke для
chat, delegation, Back/Forward, reduced motion и узкого экрана.

**Критерий:** один model-call для valid schema; ноль для preflight failure;
браузерная навигация не вызывает POST.

## Приоритет 4 — truthful progress

**Причина:** без persistent observable broker нельзя честно показывать
поэтапный progress или task ID.

**Доработка:** до broker показывать только нейтральное «выполняется». Polling
или SSE добавлять лишь вместе с наблюдаемым task lifecycle.

## Приоритет 5 — автономные приложения и revisions

**Причина:** Builder пока работает только с фиксированными шаблонами и не
создаёт revision draft/diff/rollback.

**Доработка:** отдельный safe lifecycle: model draft → static validation →
file diff/preview → explicit apply → immutable snapshot → explicit rollback.

**Критерий:** проектный чат никогда не пишет файлы; невалидный/опасный draft
не создаёт файлов; rollback создаёт новую audit-запись.
