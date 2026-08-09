# Исходящее MCP

**Исходящее MCP** означает: Yuki выступает MCP-клиентом и запускает другой локальный stdio executable. Это отдельное направление от [входящего MCP](Incoming-MCP), которое даёт IDE доступ к Yuki.

## Правила

- Выключено по умолчанию.
- Разрешены только заранее настроенные локальные stdio-серверы и точные allowlist имён tools.
- Вызов выполняется только через `call_approved_mcp_tool` с `approved: true`.
- HTTP/SSE transports, автоматический выбор tools моделью и вызовы из role pipeline не поддерживаются.
- Новый дочерний процесс не наследует environment; пользователь должен доверять каждому executable: даже локальный stdio-процесс может иметь собственные права ОС и сеть.

## Настройка

В панели управления откройте **Подключение**, добавьте локальный сервер, его абсолютный `command`, arguments, рабочую папку внутри workspace и точный список `allowedTools`. Сохранение только записывает allowlist. Затем отдельно включите **Исходящий MCP-клиент** в настройках.

Проверьте конфигурацию `approved_mcp_status`, получите каталог через `list_approved_mcp_tools`, затем сделайте один явный `call_approved_mcp_tool`. Детали формата и threat model: [mcp-client-design](https://github.com/PonomarevRA/small-yuki/blob/main/docs/mcp-client-design.md) и [mcp-client-safety-test-plan](https://github.com/PonomarevRA/small-yuki/blob/main/docs/mcp-client-safety-test-plan.md).
