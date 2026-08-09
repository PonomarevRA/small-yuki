# Испытания возможностей Yuki — 2026-08-09

## Условия

Проверка выполнена локально, без AGM и без внешних MCP-сервисов. GGUF
`models/Qwen_Qwen3.5-4B-Q4_K_M.gguf` найден. В текущем терминальном сеансе
`scripts/start-llama.sh` не видит `llama-server` в `PATH`, а loopback-порты
`127.0.0.1:8090` и `127.0.0.1:8081` не слушают. Это **не** доказывает
отсутствие runtime в standalone: macOS launcher отдельно ищет бинарник в
Application Support или в bundle. Поэтому этот отчёт не выдаёт контрактные
fake-model тесты за живой ответ Qwen.

## Результаты

| ID | Сценарий | Доказательство | Итог |
| --- | --- | --- | --- |
| C01 | Сводка/извлечение с упоминанием migration, deploy, OAuth | Регрессии `TaskOrchestrationTests` | Пройдено: упоминание предметной области не расширяет полномочия. |
| C02 | Явная команда deploy или применить миграцию | Те же тесты | Пройдено: эскалация до model-call. |
| C03 | Пять schema micro-skills | `SchemaMicroSkillExecutorTests` | Пройдено: router → explicit context packer → ровно один model-call → code-owned JSON schema. |
| C04 | Оборванный, неверный или лишний JSON | `SchemaMicroSkillExecutorTests` | Пройдено: `SchemaInvalid`, без repair/retry вызова. |
| C05 | Явные snippets/evidence | `DelegationContextPackerTests` и executor tests | Пройдено: packer не читает workspace и не превышает лимит с учётом разделителей. |
| C06 | Admission в одном host-процессе и отмена до допуска | `LocalRuntimeTests` | Пройдено: один активный запрос; отменённый запрос не уходит в HTTP-модель. |
| C07 | Приватные метрики | `LocalRuntimeTests` | Пройдено: по умолчанию выключены; при включении не содержат prompt, output, path, source или ID. |
| R01 | Полный контрактный набор | `dotnet test SmallYuki.slnx --no-restore -v:q` | Пройдено: **73/73**, 103 ms. |
| L01 | Живой UI/API и llama-server | `curl` и `bash scripts/start-llama.sh` | Не выполнено из текущего terminal-сеанса: loopback runtime не слушает; standalone runtime может использовать другой путь/окружение. |

## Вывод

P0.1–P0.3 защищены контрактными испытаниями. Утверждать качество реальной
модели, latency, BCS-поиск или поведение UI по этому запуску нельзя: для них
не было работающего runtime. Admission намеренно описывается только как
`in-process`; межпроцессной очереди нет.

## Повторный живой прогон

После запуска standalone выполнить три раза каждый сценарий: короткая сводка,
schema micro-skill с валидным JSON, schema-invalid, явный deploy и очередь из
двух запросов. Зафиксировать latency, `finish_reason`, число HTTP-запросов,
статус admission и фактический ответ модели. Не записывать prompt/response в
метрики или постоянную память.
