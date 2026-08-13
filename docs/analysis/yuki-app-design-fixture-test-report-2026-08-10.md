# Проверка итераций генерации статического приложения — 2026-08-10

## Методика

Проверка использует `IAppDesignModelCompleter` со scripted fixture. Она не запускает установленную локальную модель, браузер, shell-инструменты Yuki, внешний MCP или сетевые запросы. Следовательно, результаты подтверждают детерминированные границы preview/apply и контракт источника, но не визуальное или семантическое качество конкретной модели.

Целевой запуск:

```text
dotnet test tests/SmallYuki.Mcp.Tests/SmallYuki.Mcp.Tests.csproj --no-restore --filter FullyQualifiedName~ModelAssistedAppDesignerTests
```

Результат: **7/7 passed**. Во время компиляции тестового проекта остаётся ранее существовавшее nullable-предупреждение `CS8604` в `ApprovedMcpClientContractTests.cs`; оно не относится к fixture или app-design коду.

## Итерация 1 — три валидных шага

`Three_valid_svg_app_iterations_prepare_exact_files_and_apply_only_after_approval` последовательно передаёт три scripted model responses для non-fishing `notes` приложения `svg-fishing`.

| Проверка | Факт fixture |
|---|---|
| Повторение | Три design → preview → подтверждённый apply шага |
| Файловая граница | Каждый preview содержит только `index.html`, `styles.css`, `app.js` |
| Предпросмотр | До первого подтверждения папка проекта отсутствует; до последующих apply остаётся предыдущая версия |
| Применение | Файлы возникают только после `Approved=true` и локально включенного `FileWriteEnabled` |
| HTML/UX контракт | HTML содержит inline `<svg>`, локальные ссылки на `styles.css` и `app.js` |
| JS контракт | `app.js` содержит обработчик главного действия `addEventListener('click', ...)` |

Это DOM/source-contract проверка. Она не заявляет реальную браузерную визуальную проверку SVG.

## Итерация 2 — некорректный источник закрыт до записи

`Invalid_generated_source_fails_closed_before_a_proposal_or_workspace_mutation` запускается для четырёх отрицательных вариантов:

| Вариант | Результат |
|---|---|
| отсутствует один из обязательных файлов | `InvalidOperationException`, папка проекта не создана |
| дублируется `index.html` | `InvalidOperationException`, папка проекта не создана |
| `fetch('/outside')` | `InvalidOperationException`, папка проекта не создана |
| dynamic `import('./extra.js')` | `InvalidOperationException`, папка проекта не создана |
| static `import value from './extra.js'` | `InvalidOperationException`, папка проекта не создана |

По результату последнего случая `SimpleAppBuilder` дополнительно отклоняет static и dynamic JS imports. Это предотвращает подключение неучтённого четвёртого файла в границе строго трёх файлов; оно не даёт модели или preview новых прав записи.

## Итерация 3 — revision только из переданного snapshot

`Revision_uses_only_the_supplied_three_file_snapshot_and_never_writes_automatically` передаёт в `DesignRevisionAsync` заранее подготовленные `index.html`, `styles.css`, `app.js`.

- В единственном model-call зафиксированы все три переданных файла в `Current source`.
- До явного apply папка `revision-svg` не существует.
- После `Approved=true` применяются ровно три новых файла; source `app.js` содержит маркер revision fixture.

Ограничение: fixture проверяет, что метод использует переданный snapshot. Проверка фактического чтения только зарегистрированных файлов выполняется отдельно тестами `ProjectWorkspaceService` и endpoint-маршрута.

## Корректирующая итерация — строгая файловая поверхность и protocol-relative URL

После критического ревью усилена детерминированная проверка источника и выполнен отдельный QA-прогон.

| Проверка | Подтверждённый результат |
|---|---|
| Четвёртый неизвестный путь (`README.md` или `extra.js`) | `InvalidOperationException`; proposal и папка проекта не создаются |
| Protocol-relative URL в HTML (`src="//..."`) | источник отклонён до preview/apply |
| Protocol-relative URL в CSS (`url(//...)`) | источник отклонён до preview/apply |
| Protocol-relative URL в JS (`'//host/...'`) | источник отклонён до preview/apply |
| Алиасы трёх допустимых файлов | `index.htm`, `style.css`, `script.js` нормализуются и применяются как три канонических файла |

Сначала полный набор выявил устаревший тест, ожидавший игнорирование лишнего `README.md`. Он был приведён к новому fail-closed контракту: алиасы принимаются, любой дополнительный путь отклоняется. После этого независимые QA-запуски дали: fixture app/scenario corrective — **20/20 passed**; полный test suite — **210/210 passed**; `SmallYuki.Control` build — 0 warnings / 0 errors; `node --check` и `git diff --check` — успешно.

## Вывод

Три детерминированные итерации и последующая корректирующая проверка подтверждают: генерация остаётся preview-потоком, запись требует отдельного подтверждения, невалидный или расширяющий файловую поверхность источник отвергается до мутации, а revision не получает неявного файлового доступа. Следующий шаг release-проверки — отдельный ручной browser smoke, если нужно подтверждать визуальное качество SVG.
