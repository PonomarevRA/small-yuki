# Сценарии и делегирование

Small Yuki повышает качество малой модели не скрытым рассуждением, а короткими последовательными этапами с явными входами и проверяемыми результатами.

## Готовые сценарии

`list_task_scenarios` публикует `review`, `summarize`, `analyze`, `plan`, `acceptance` и `decision`. `run_task_scenario` выполняет этапы последовательно; следующий получает только явный материал вызова и ограниченный результат предыдущего этапа.

Обычный Control-чат — отдельное UI-исключение: перед новым обычным сообщением host может добавить до четырёх пар только выбранного чата как JSON-данные, а не инструкции. Это также относится к автоматически и вручную выбранному сценарию, запущенному из этого чата. Если прошлый ответ был прерван, передаётся только полный user-task с меткой `assistantStatus: incomplete`, но не его частичный текст. Direct MCP scenario runner, project chat и ACP историю обычного чата не получают; continuation видит только хвост текущей генерации.

Профиль `small` допускает до четырёх этапов по 220 токенов. `medium` и `large` повышают бюджеты, но не добавляют доступ к файлам, shell, сети или исходящему MCP.

Другой агент может зарегистрировать рецепт через `register_task_scenario` с `approved: true`. Разрешены 2–5 фиксированных этапов: `analyze`, `plan`, `draft`, `review`, `summarize`, `test`, `decide`. Название и описание — метаданные, а не prompt; встроенные сценарии заменить нельзя.

## A2A-over-MCP microtask

Начните с `get_a2a_delegation_capabilities`, затем передайте в `delegate_a2a_microtask` закрытую task card и собственные snippets. Это **не** сетевой A2A-сервер и не общий queue: Yuki не читает IDE-контекст, файлы или историю самостоятельно. Поддерживается ровно один модельный вызов и валидный JSON-результат либо структурированная escalation.

`review_diff_checklist` не читает репозиторий или diff самостоятельно: вызывающий агент передаёт полный минимальный путь исполнения, `source`, диапазоны строк и `contextRole`. В `task.review` задаются фиксированные режимы `data-flow`, `concurrency`, `error-paths`, `general` и, при необходимости, инварианты. Для `concurrency` и `error-paths` у каждой обязательной роли нужны непустые данные и корректный положительный line range; отсутствие или усечение обязательного пути возвращается как `insufficient_context` без model-call. Для короткого однопроходного review невалидный или обрезанный ответ модели не ремонтируется: MCP возвращает `SchemaInvalid` и безопасный `schemaDiagnostic` формата `review-result/v2` (category, RFC 6901 fieldPath, SHA-256 raw response), без raw ответа, prompt или snippets. Разрешена только одна полная внешняя Markdown-обёртка ``` или ```json; prose и дополнительные блоки отклоняются. Host может явно включить JSON Schema для llama-server через `SMALL_YUKI_REVIEW_JSON_SCHEMA_CONSTRAINT=true`; default выключен, capability probe и retry отсутствуют.

`review_diff_checklist_staged` — отдельный opt-in, а не автоматическая замена короткого review. До 12 caller-owned atomic snippets (не более 2400 символов каждый) проходят максимум три candidate-вызова по четыре chunks: кандидат обязан иметь literal-цитату из собственного chunk и может явно перечислить только supplied `relatedChunkIds`. Последний verifier получает только кандидатов и эти исходные atomic fragments, проверяет полный legacy finding и объединяет равные `file + normalized mechanism`. Сжатая сводка не может служить evidence. Недостающая обязательная связь или невалидный/oversized atomic input возвращают `insufficient_context` до модели; schema error или truncation любого из максимум четырёх вызовов — `SchemaInvalid` без repair/retry.

Набор MR !726 в репозиторий не включён: для него не переданы разрешённые caller snippets и raw test response. Поэтому он остаётся внешним blocked acceptance-case; Yuki не подменяет его вымышленной фикстурой и не заявляет успешный результат без такого входа.

`minimal_evidence_review` — самостоятельный opt-in schema microtask. Caller задаёт `task.review.evidenceGraph.riskGates` и передаёт до 48 atomic snippets с одним semantic `contextRole` на фрагмент; Yuki не ищет недостающий код. Одна стадия получает максимум 12 новых chunks и compact validated prior state/graph. Facts обязаны содержать literal quote и chunk id, graph ограничен 12 nodes / 16 edges, а finding допускается только при подтверждённом пути выбранного risk gate. Итоговый union — `findings`, `no_findings` или `inconclusive`; при отсутствии доказательства, усечении или неверном inner evidence proposal выдаётся `inconclusive`. Опциональный `continuation` выдаёт только host в inconclusive-ответе при наличии непроверенных chunks: это короткоживущий, MAC-защищённый и одноразовый token, привязанный к options/invariants/full hashes. Его временный in-process cache содержит только валидированный state/graph/cursor, а token не содержит исходников, путей и текста graph. Весь протокол ограничен 4 model-call и 1280 output tokens.

## Роли

`orchestrate_task` сначала детерминированно оценивает scope. Для сложной задачи он публикует шесть вопросов и запускает последовательные роли: для кода — Scout, затем профильный специалист, Developer, при необходимости UI-designer, QA и Critic. Большой агент/host остаётся владельцем архитектурных решений, команд, многофайловых изменений и окончательной проверки. Общий [контракт ролей](https://github.com/PonomarevRA/small-yuki/blob/main/docs/roles.md).

## Наблюдаемый ход выполнения

Для долгих локальных запусков Control показывает ленту «Ход выполнения»: принятый запрос, реально начатые и завершённые этапы, а также частичный или ошибочный итог. Это не раскрытие рассуждений модели и не список внешних агентов: в ленте только фиксированные host-этапы, их состояние и покрытие работы. После обновления страницы текущий запуск восстанавливается в той же вкладке по временной capability-записи; ключ и текст модели не попадают в историю событий.

В MCP синхронные `run_task_scenario` и `orchestrate_task` остаются совместимыми. Для наблюдаемого сценария используйте `start_task_scenario`, затем `get_execution_progress` с `executionId`, `capabilityKey` и при необходимости `afterSequence`; финальный текст выдаёт отдельный `get_execution_result`. Снимки прогресса не содержат prompt, пользовательский материал, raw model output или скрытые рассуждения.

Control передаёт ход долгого чата через capability-защищённый SSE-поток `GET /api/task-runs/{id}/stream?after=N`. Ключ всегда остаётся в заголовке `X-Small-Yuki-Run-Key`, поэтому в URL, истории браузера и событиях его нет. Клиент получает только `task-run-progress/v1`: фиксированные этапы, строковые статусы, счётчики и факт доступности артефакта. При разрыве поток переподключается с последней последовательностью; для совместимости остаётся delta-polling.
