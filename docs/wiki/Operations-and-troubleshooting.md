# Эксплуатация и диагностика

## Быстрая проверка

1. Убедитесь, что `llama-server` запущен на loopback URL.
2. Проверьте, что MCP/ACP получил существующий абсолютный workspace.
3. Вызовите `small_yuki_health` из подключённого MCP-клиента.
4. При проблеме с внешним сервером Yuki проверьте `approved_mcp_status`, затем каталог `list_approved_mcp_tools`.

## Частые причины

| Симптом | Что проверить |
| --- | --- |
| MCP не появляется в IDE | Bundle executable существует, сервер включён, чат/подключение перезапущены |
| Ошибка при запуске | `SMALL_YUKI_WORKSPACE_ROOT` абсолютен, каталог существует и не является symlink |
| Нет ответа модели | Локальный `llama-server`, loopback URL и лимиты очереди |
| Долгий ответ оборван | `SMALL_YUKI_MAX_RESPONSE_TOKENS`, `SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS`, нагрузку модели |
| Внешний MCP недоступен | Глобальный switch, allowlist ID/tool и `approved: true` |

Одна генерация `llama-server` активна одновременно; очередь по умолчанию допускает ещё 16 запросов. Не воспринимайте успешный `small_yuki_health` как проверку вашего кода: это диагностика локального runtime.

Полная процедура установки и обновления: [macOS installation](https://github.com/PonomarevRA/small-yuki/blob/main/docs/macos-install-and-update.md).
