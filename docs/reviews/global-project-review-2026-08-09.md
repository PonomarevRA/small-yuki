# Глобальное ревью Small Yuki — 2026-08-09

## Результат

Small Yuki остаётся правильно ограниченным локальным помощником: модель видит
только явный текст, `llama-server` доступен только на loopback, а записи и
вызовы внешнего MCP требуют отдельной policy/approval. Проекту нужна не новая
ролевая модель, а более ясная интеграция **входящего** MCP и публичная
навигация по документации.

Ревью выполнено командой без AGM: Scout, Architect, QA/UI-designer и Critic
сверяли факты с исходниками и документацией. Реализация не передавалась
локальной модели как скрытый контекст.

## Роли и владение

Все обязательные роли уже описаны в [roles.md](../roles.md): Оркестратор,
Архитектор, Разработчик, QA, UI-designer и Критик. Scout, контекст-куратор и
Policy guardian уже покрывают безопасную декомпозицию. Для документационной
задачи добавляется только узкий владелец: **Technical writer / documentation
IA**. Он не меняет продуктовую семантику или policy.

| Артефакт | Единственный владелец | Проверяющая роль |
| --- | --- | --- |
| Явный workspace для standalone inbound MCP | Developer | QA + Critic |
| Wiki source и навигация | Technical writer | QA/UI-designer + Critic |
| Архитектурные backlog-задачи | Architect | Critic |
| Приоритеты и границы | Orchestrator | Archivist/context-curator |

## Подтверждённые находки

1. **P0 — направление MCP легко перепутать.** В README хорошо описан
   исходящий Yuki-as-client allowlist, но внешнему IDE-клиенту нужен отдельный
   входящий stdio MCP. Standalone wrapper существует, однако его workspace
   ранее молча брался из `~/Documents`.
2. **P0 — публичная документация не имеет Wiki-навигации.** README и
   `CODE_SUMMARY.md` содержат полезные детали, но не являются краткой
   структурированной документацией для нового пользователя GitHub.
3. **P1 — admission control локален процессу.** MCP, Control и ACP создают
   отдельные in-process ограничения запросов к одной модели. Перед созданием
   общего broker/lease нужно принять отдельное архитектурное решение и
   измерить конкурирующую нагрузку.
4. **P1 — ACP требует protocol-level проверки.** Он сознательно text-only,
   но не имеет отдельного набора transcript-тестов `initialize → session →
   prompt → cancel`.
5. **P1 — исходящему MCP нужен lifecycle hardening.** Текущий allowlist и
   явный approval защищают первый релиз; hash identity executable, restart
   state и metadata audit относятся к отдельной security-задаче.

## Исполняемый план

Каждый пункт — отдельная задача с владельцем и независимым определением
готовности. В этой поставке реализуются первые две задачи; остальные остаются
явным backlog, а не неявным расширением scope.

| ID | Приоритет | Задача | Владелец | Definition of done |
| --- | --- | --- | --- | --- |
| GPR-1 | P0 | Явный workspace для standalone inbound MCP | Developer | MCP wrapper принимает `--workspace`; существующая валидация `YukiOptions` отклоняет неверный root; поведение без аргумента совместимо. |
| GPR-2 | P0 | GitHub Wiki source и роль документации | Technical writer | Версионируемые страницы в `docs/wiki`, индекс и sidebar, ссылки из README, разделение inbound MCP / outbound MCP / ACP. |
| GPR-3 | P1 | Глобальный admission между host-процессами | Architect | Отдельное ADR с вариантом broker/lease, load-profile и integration acceptance до реализации. |
| GPR-4 | P1 | MCP/ACP transcript smoke tests | QA | Тесты handshake, tools/list, workspace rejection и ACP cancel с fake llama-server. |
| GPR-5 | P1 | Lifecycle и trust исходящего MCP | Architect + Developer | Executable identity, state/audit и crash/timeout tests без ослабления explicit approval. |
| GPR-6 | P1 | Публикация GitHub Wiki | Release/integration owner | После появления `origin` отдельный wiki remote `<owner>/<repo>.wiki.git` получает проверенный mirror; не смешивается с кодовым push. |

## Непереговорные границы

- Ни Wiki, ни сценарии не выдают модели shell, сеть, IDE-контекст или
  filesystem-доступ.
- Для входящего MCP workspace должен быть явным в каждом IDE-примере.
- Внешний MCP child process остаётся local stdio-only, allowlisted и
  caller-approved.
- GitHub Wiki — удобное представление versioned `docs/`, а не второй источник
  правды.

## Источники

- [README.md](../../README.md)
- [CODE_SUMMARY.md](../../CODE_SUMMARY.md)
- [roles.md](../roles.md)
- [YukiMcpTools.cs](../../src/SmallYuki.Mcp/Transport/Mcp/YukiMcpTools.cs)
- [macos-mcp-wrapper.sh](../../scripts/macos-mcp-wrapper.sh)
- [AcpLaunchOptions.cs](../../src/SmallYuki.Acp/AcpLaunchOptions.cs)
