# Варианты улучшения Small Yuki по результатам тестов

## P0 — точность и безопасность

### 1. Контекстные отрицания и предметные упоминания в router

**Проблема:** R02 ошибочно заблокировал сводку из-за слова «миграция».

**Варианты:**

1. Контекстное правило: разрешать слова `миграция`, `deploy`, `OAuth` в
   summarization/extraction, если пользователь просит только сжать или
   извлечь текст.
2. Разделить action-intent и mentioned-domain: эскалировать только повелительное
   требование выполнить действие, а не его цитирование.
3. Передавать такие task cards через новый deterministic `DelegationRouter`, а
   не через общий chat scope policy.

**Рекомендация:** 2 + 3. Критерий: 3/3 summary/extract запросов с упоминанием
опасных слов проходят без model tool expansion; реальные запросы на deploy
по-прежнему эскалируются.

### 2. Подключить P0.3 schema micro-skills

`DelegationRouter` и `DelegationContextPacker` существуют как foundation,
но `classify_issue`, acceptance criteria, test matrix, changelog и diff
checklist ещё не имеют executor/API. Добавить один model-call, client-side JSON
validation и `schema-invalid` escalation без repair-loop.

Перед включением добавить endpoint/MCP contract tests: router и packer сейчас
не вызываются рабочими UI/MCP маршрутами.

### 3. Ввести честный admission status и приватные метрики

Текущая сериализация действует только в одном процессе. До отдельного
loopback broker UI обязан называть состояние `in-process`, а не общей очередью.
Метрики должны быть opt-in и содержать только kind, длины, фазы, latency и
эскалацию — без prompt, output, путей и ID.

## P1 — handoff и удобство

### 4. Экран «Делегирование»

Отдельный UI: карточки «Сжать», «Извлечь», «Карта файлов», «Проверить
черновик», «Найти в памяти»; preflight/context count, provenance, compact
handoff и закрытый trace. Back/Forward восстанавливает draft, но не повторяет
model call.

### 5. Реальный progress вместо имитации

Добавить task ID и polling/SSE только после admission broker. До этого UI
должен показывать нейтральное «выполняется», а не поочерёдные стадии thinking.

### 6. Автономные приложения и revisions

Template flow полезен для безопасных утилит, но не покрывает запрос «создай
игру из описания и потом измени в чате». Нужен отдельный ограниченный режим:
model draft → static validator → preview/diff → explicit apply → revision
snapshot/rollback. Не выдавать модели shell, сеть или автоматическую запись.

## Приоритет реализации

1. Исправить false escalation R02 и добавить регрессионный тест.
2. Подключить schema executor к router/packer.
3. Добавить privacy metrics и truthful admission status.
4. Реализовать UI «Делегирование» и compact handoff.
5. После измерений решить вопрос loopback broker; persistent queue и embedding
profile остаются выключенными P2.
