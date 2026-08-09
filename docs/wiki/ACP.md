# ACP (экспериментально)

ACP — отдельный stdio-адаптер для текстовых сессий в ACP-совместимой среде. Для надёжного вызова инструментов из внешних агентов используйте [входящее MCP](Incoming-MCP); ACP не меняет границы прав ядра.

## Подключение из bundle

```text
command: $HOME/Applications/Small Yuki.app/Contents/MacOS/small-yuki-acp
args: ["--workspace", "/absolute/path/to/your/workspace"]
```

Также поддерживается форма `--workspace=/absolute/path/to/your/workspace`. Аргумент имеет приоритет над `SMALL_YUKI_WORKSPACE_ROOT`; путь должен быть абсолютным, существующим каталогом и не symbolic link. Bundle и workspace независимы, поэтому source checkout Yuki не нужен.

ACP не предоставляет модели filesystem, terminal, сеть или произвольные MCP tools. Он обрабатывает только текстовые сессии локальными безопасными задачами.
