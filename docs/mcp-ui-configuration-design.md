# UI-конфигурация исходящего MCP

## Статус и цель

Сейчас экран «Подключение» умеет только показать состояние allowlist: это
соответствует текущему сообщению «серверов нет», но не позволяет пользователю
добавить сервер без ручного редактирования `mcp-servers.json`. Следующая
итерация добавляет **локальный редактор конфигурации** для исходящего MCP.
Он не является каталогом MCP-серверов, не запускает discovery и не даёт модели
автоматически выбирать или вызывать tools.

Граница остаётся прежней: Yuki запускает только заранее одобренный локальный
`stdio` executable, с пустым inherited environment и точным allowlist tools.
HTTP, Streamable HTTP, SSE, URL, OAuth и remote discovery не являются частью
этой функции.

### Реализованный срез

Control UI теперь редактирует полный локальный allowlist через `GET` и `PUT`
`/api/mcp-client/configuration`. Перед атомарным сохранением менеджер проверяет
весь документ; при этом child-процесс не запускается. В форме есть BCS Gateway
preset с ID `bcs-mcp-gateway` и аргументом `gateway`, но путь к command и
точный allowlist пользователь указывает сам. Revision, отдельный validate
endpoint, file picker и hash-pinning ниже остаются следующими итерациями.

## Роли и ответственность

| Роль | Ответственность |
| --- | --- |
| Пользователь | Выбирает известный локальный executable, рабочую папку и точные tools. |
| UI | Показывает draft, предупреждения и последствия; не интерпретирует tool descriptions как доверенные. |
| Control API | Валидирует draft, сохраняет только полный валидный config атомарно и отдаёт безопасный status. |
| `ApprovedMcpClientManager` | Повторно валидирует конфигурацию и вызывает только allowlisted `stdio` tool. |
| Модель | Не выбирает server/tool и не получает право прямого вызова. |

## Целевой REST-контракт

Все endpoints доступны только на existing loopback Control UI. Они не должны
открывать порт в LAN и не возвращают arguments, environment, stderr или
результаты tools без отдельного явного вызова.

| Endpoint | Назначение | Результат |
| --- | --- | --- |
| `GET /api/mcp-client/configuration` | Получить editable allowlist. | Реализовано: `200`, пустой список при отсутствии файла. |
| `PUT /api/mcp-client/configuration` | Проверить и атомарно сохранить полный allowlist без запуска child-process. | Реализовано: `204` или `400`. |
| `POST /api/mcp-client/config/validate` | Проверить draft отдельно от сохранения. | Будущий этап. |
| `PUT /api/mcp-client/config` | Сохранить revision-checked draft с `If-Match`. | Будущий этап. |
| `GET /api/mcp-client/status` | Показать enabled state и IDs, не создавая child process. | Уже реализован. |
| `PUT /api/policy` | Сохраняет global switch `mcpClientEnabled`; не создаёт доверие к новому серверу. | Уже реализован. |

Запрос `PUT` принимает одну полную декларацию, а не partial patch:

```json
{
  "servers": [
    {
      "id": "bcs-local",
      "command": "/absolute/path/to/trusted-bcs-mcp",
      "arguments": ["--stdio"],
      "workingDirectory": "/absolute/path/inside/approved-workspace",
      "allowedTools": ["search", "get_status"]
    }
  ]
}
```

Идентификатор — UI-метка, не shell command. Команда и arguments передаются в
`ProcessStartInfo.ArgumentList`; никаких `sh -c`, URI или строковых команд.
Текущий runtime уже требует абсолютный существующий executable, уникальный ID,
непустой exact allowlist и working directory внутри
`SMALL_YUKI_WORKSPACE_ROOT`. API не должен ослаблять эти проверки.

В целевом контракте `revision` — SHA-256 canonical JSON без форматирования. Он предотвращает
ситуацию, когда две вкладки молча перезаписывают разную конфигурацию. После
сохранения server switch остаётся выключенным, пока пользователь не подтвердит
новую или изменённую запись в том же UI-сеансе.

## Атомарная запись и audit

1. API десериализует body в DTO, ограничивает размер (например, 64 KB) и
   выполняет все проверки до каких-либо изменений на диске.
2. Оно canonical-serializes валидную конфигурацию в файл-сосед
   `mcp-servers.json.<random>.tmp` с правами `0600`.
3. Буфер синхронизируется, затем временный файл атомарно заменяет
   `mcp-servers.json` в **той же** директории. Нельзя использовать copy/delete
   или путь из запроса.
4. В следующей итерации после rename API повторно читает файл и сверяет revision; при ошибке
   временный файл удаляется, предыдущий config сохраняется.
5. В audit JSONL пишутся timestamp, actor=`local-ui`, old/new revision,
   server IDs и hashes executable-файлов. Arguments, tool input/output и
   secrets не пишутся.

Если конфиг испорчен внешним редактором, `GET status` и UI должны показать
диагностику «конфигурация невалидна», но не запускать частично прочитанный
сервер. В UI предлагается открыть исходный путь и заменить его только через
полную валидную форму.

## Взаимодействие в UI

На «Подключение» добавляется блок **«Исходящие локальные MCP-серверы»**:

1. При первом открытии показываются «Серверов нет» и кнопка «Добавить
   локальный сервер», а не инструкция выполнить `mcp list`.
2. Форма собирает ID, executable через file picker, аргументы отдельными
   строками, рабочий каталог через folder picker и exact tool allowlist.
3. «Проверить» вызывает validate endpoint. Проверка не запускает бинарник и
   поэтому не может доказать, что tools существуют или безопасны.
4. Перед сохранением UI показывает итоговую карточку: путь, SHA-256, folder,
   список tools, отсутствие inherited env и предупреждение, что executable
   работает с правами текущего macOS-пользователя.
5. После сохранения пользователь отдельно включает global `MCP client` в
   Settings. Изменение command/arguments/workingDirectory или executable hash
   сбрасывает локальное одобрение. Удаление сервера требует отдельного
   confirmation; у него нет «удалить всё».
6. «Показать tools» — отдельное явное действие после enable. Оно может создать
   краткоживущий `stdio` child process, фильтрует его каталог allowlist и
   никогда не передаёт raw descriptions модели.

UI должен объяснять текущий state простым текстом: «нет настроенных серверов»,
«настроен, но policy выключена», «готов», «конфигурация невалидна», «tool
выполняется», «ошибка». Не показывать пользователю вводящую в заблуждение
фразу, что сеть гарантированно отсутствует: controller запрещает только
сетевые **MCP transports**, но выбранный child executable технически может
сам открыть сеть.

## BCS preset: шаблон, а не автодоверие

Название `mcp-bcs` неоднозначно: в проекте нет установленного бинарника или
подтверждённого протокола BCS. Поэтому UI может дать лишь preset «BCS local
gateway», который заполняет безопасную структуру, но оставляет все
доверительные данные пустыми:

| Поле | Значение preset | Что вводит пользователь |
| --- | --- | --- |
| `id` | `bcs-mcp-gateway` | Может изменить на уникальное имя. |
| `command` | пусто | Абсолютный путь к уже установленному trusted BCS executable. |
| `arguments` | `gateway` | Для известного BCS compose wrapper; другой BCS-процесс может требовать другой documented stdio argument. |
| `workingDirectory` | current workspace | Можно выбрать только папку внутри `SMALL_YUKI_WORKSPACE_ROOT`. |
| `allowedTools` | пустой список | Точные read-only имена tools из документации или ручной проверки пользователя. |
| `transport` | фиксированно `stdio` | Не редактируется. |
| `environment` | отсутствует | Не предлагается в MVP. |

Preset не скачивает BCS, не выполняет `mcp list`, не ищет PATH и не включает
политику. Первое соединение создаётся только после явного включения и отдельной
кнопки discovery/catalog. Для BCS, который требует сетевой доступ, токен,
browser login, write/delete tool или произвольную shell-команду, preset должен
отказать с объяснением: это вне local-read-only MCP MVP и требует отдельного
security review.

## Threat model

| Угроза | Защита |
| --- | --- |
| UI подсовывает shell/URL вместо executable | DTO принимает один absolute executable и список args; shell и HTTP transport отсутствуют. |
| Prompt injection требует «подключить любой MCP» | Только пользователь в UI создаёт config; модель не имеет config endpoint и не инициирует calls. |
| Подмена binary после одобрения | UI показывает hash; новый hash сбрасывает approval. Runtime pinning hash — обязательное продолжение до автозапуска. |
| Утечка env/secrets в BCS | `InheritEnvironmentVariables=false`, environment не редактируется в MVP, audit редактируется. |
| Опасный tool description/result | Raw description не попадает модели; tool result — data с ограничением размера и provenance. |
| BCS использует сеть сам | Пользователь явно доверяет executable; no-network claim не делается. URL transports остаются запрещены. |
| Конфликт вкладок/сбой записи | Revision + write-temp-fsync-atomic-rename, старый файл не перезаписывается частично. |

## Известные ограничения и acceptance criteria

Эта итерация не делает Qwen автономным tool-user: явная фраза пользователя
«через bcs-mcp» может запустить только заранее заданный read-only
`confluence.search_saved_chunks`, а модель получает ограниченный результат как
данные. Нет remote MCP, OAuth, пакетного каталога, secret manager, выбора
произвольного tool моделью, per-call UI approval и гарантии изоляции
произвольного trusted process.

Готовность к поставке:

- новый UI создаёт валидный local stdio config без ручного JSON;
- невалидный или конфликтующий config не меняет существующий файл;
- BCS preset нельзя сохранить без command и exact allowlist;
- после restart сохраняются config и policy, но child process не стартует сам;
- status не запускает процесс, а explicit tool catalog/call проходит global
  policy, server allowlist, tool allowlist и существующее `approved: true`.
