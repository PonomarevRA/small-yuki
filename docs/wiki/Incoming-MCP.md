# Входящее MCP: Codex, Cursor и Rider

**Входящее MCP** означает: Codex, Cursor или Rider запускает Small Yuki как локальный MCP-сервер и вызывает его инструменты. Это не то же самое, что [исходящее MCP](Outbound-MCP), где уже Yuki запускает доверенный локальный сервер.

## Общая конфигурация

После установки bundle используйте:

```text
command: $HOME/Applications/Small Yuki.app/Contents/MacOS/small-yuki-mcp
arguments: [--workspace, /absolute/path/to/your/workspace]
environment:
  SMALL_YUKI_WORKSPACE_ROOT: /absolute/path/to/your/workspace
```

Передайте workspace одним из способов: аргументом `--workspace <path>` (или `--workspace=<path>`) либо переменной `SMALL_YUKI_WORKSPACE_ROOT`. Если указаны оба, аргумент имеет приоритет. Это существующий абсолютный каталог, не symbolic link; он задаёт границу для `read_local_file` и подтверждённых записей. MCP-wrapper запускается из standalone bundle, поэтому путь к checkout Small Yuki не требуется. Если ни аргумент, ни переменная не переданы, wrapper использует `$HOME/Documents`; для работы с конкретным репозиторием указывайте его явно.

Перед подключением должен работать локальный `llama-server` (если нужны модельные инструменты). Сам MCP-server общается с клиентом по stdio: не открывайте HTTP-порт и не ожидайте сетевого A2A-сервера.

## Codex

В настройках MCP текущего Codex добавьте сервер `small-yuki`, укажите общий `command`, `arguments` с `--workspace` и/или `environment` выше. Затем начните новый/обновите текущий чат и вызовите `small_yuki_health` или `list_task_scenarios`.

## Cursor

В настройках MCP Cursor добавьте stdio server `small-yuki` с теми же тремя полями. Не подставляйте путь к проекту Yuki в `command`: workspace передаётся отдельным аргументом или переменной. После сохранения перезапустите MCP-подключение в Cursor и проверьте `small_yuki_health`.

## Rider

В **Settings → Tools → MCP Servers** добавьте сервер со значениями:

```text
Command: /Users/<you>/Applications/Small Yuki.app/Contents/MacOS/small-yuki-mcp
Arguments: --workspace /absolute/path/to/your/workspace
Environment: SMALL_YUKI_WORKSPACE_ROOT=/absolute/path/to/your/workspace
```

Оставьте один способ передачи workspace, если Rider не требует оба: аргумент имеет приоритет над environment. Включите сервер и перезапустите Codex-чат Rider. После этого должны быть видны, например, `summarize_text`, `list_task_scenarios` и `small_yuki_health`.

## Типичные ошибки

- **Инструментов нет:** проверьте, что сервер включён в MCP-клиенте, и перезапустите чат.
- **Ошибка workspace:** передан не абсолютный каталог, его нет на диске или он является символьной ссылкой.
- **Модельный вызов не отвечает:** запустите `llama-server` и проверьте `SMALL_YUKI_LLAMA_BASE_URL` (только loopback HTTP).
- **Путь с пробелом:** UI должен хранить весь путь как одно значение `command`, а не разделять его на arguments.
