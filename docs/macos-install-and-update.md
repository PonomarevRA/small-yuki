# macOS: отдельное приложение и обновления

`Small Yuki.app` — локальный bundle. Само приложение можно безопасно заменять при обновлении: пользовательские данные никогда не лежат внутри `.app`.

## Постоянные данные

По умолчанию всё находится здесь:

```text
~/Library/Application Support/small-yuki/
├── lancedb/          # LanceDB: память и политика
├── history.jsonl     # история обработанных запросов
├── models/           # GGUF-модель
├── runtime/          # llama-server (если положить его сюда)
├── logs/             # журналы UI и llama-server
└── app-backups/      # прежние .app после обновлений
```

На этом Mac в `runtime/` установлен официальный `llama.cpp` b9637 для Apple Silicon (`llama-server`, SHA-256 архива: `72a93f3e68c31de3e438d462669aad1fcdb423b995e9c41033cc7d27a9a3ac69`). Обновление `.app` его не заменяет.

Эту папку не удаляют ни `install-macos-app.sh`, ни `update-macos-app.sh`. Для резервной копии достаточно скопировать весь каталог при остановленном приложении.

## Первичная установка

Из корня репозитория:

```bash
chmod +x scripts/*macos*.sh
scripts/install-macos-app.sh
open "$HOME/Applications/Small Yuki.app"
```

Скрипт кладёт модель в постоянное хранилище только если там ещё нет файла. Если `llama-server` не установлен в PATH, положите исполняемый файл в:

```text
~/Library/Application Support/small-yuki/runtime/llama-server
```

По умолчанию модель не дублируется внутри `.app`, поэтому очередное обновление не копирует несколько гигабайт. Для переносимого bundle с копией GGUF задайте `SMALL_YUKI_BUNDLE_MODEL=1`.

Для полностью self-contained .NET bundle перед установкой используйте:

```bash
SMALL_YUKI_SELF_CONTAINED=1 scripts/install-macos-app.sh
```

## Обновление без потери данных

1. Закройте приложение.
2. Получите изменения в исходниках.
3. Если изменились `.csproj` или версии NuGet-пакетов, один раз выполните `dotnet restore SmallYuki.slnx`. Self-contained скрипт сам выполняет restore для `osx-arm64`; при работе без сети он использует уже закешированные пакеты.
4. Выполните:

   ```bash
   scripts/update-macos-app.sh
   ```

Скрипт собирает новый bundle во временной папке, переносит прежний `.app` в `app-backups/`, затем атомарно ставит новый. Каталог `~/Library/Application Support/small-yuki` не изменяется.

## MCP и ACP из bundle

После установки используйте исполняемые файлы:

```text
$HOME/Applications/Small Yuki.app/Contents/MacOS/small-yuki-mcp
$HOME/Applications/Small Yuki.app/Contents/MacOS/small-yuki-acp
```

Они автоматически выбирают тот же каталог данных, что и приложение.

## Перенос или восстановление

Чтобы перенести состояние на другой Mac, скопируйте каталог `~/Library/Application Support/small-yuki` и установите bundle той же или более новой версии. Не переносите `Small Yuki.app` как единственную резервную копию: он намеренно не является хранилищем данных.
