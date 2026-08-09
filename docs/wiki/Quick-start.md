# Быстрый старт

## Что нужно

- macOS и установленный bundle `Small Yuki.app`;
- локальный `llama-server` и совместимая GGUF-модель;
- существующий абсолютный путь рабочего каталога для MCP/ACP.

Для подключения агента не нужен checkout исходников: после установки используются executable из bundle.

## Установка bundle из исходников

Этот шаг нужен только тому, кто собирает приложение. Из корня репозитория:

```bash
chmod +x scripts/*macos*.sh
scripts/install-macos-app.sh
```

По умолчанию bundle находится в `$HOME/Applications/Small Yuki.app`, а постоянные данные — в `$HOME/Library/Application Support/small-yuki`. Обновление bundle не удаляет эти данные. Подробнее: [установка и обновление macOS](https://github.com/PonomarevRA/small-yuki/blob/main/docs/macos-install-and-update.md).

## Подготовить модель

Запустите `llama-server` локально. В development-варианте помогает `scripts/start-llama.sh`; для bundle можно положить executable в `$HOME/Library/Application Support/small-yuki/runtime/llama-server`. Yuki принимает только HTTP loopback URL; адрес по умолчанию — `http://127.0.0.1:8081/v1/`.

## Проверить готовность

Подключите MCP-клиент по инструкции [Incoming MCP](Incoming-MCP), затем вызовите `small_yuki_health`. Успешная проверка подтверждает доступность локального `llama-server`, LanceDB и очереди, но не означает, что выполнены тесты или действия в вашем проекте.
