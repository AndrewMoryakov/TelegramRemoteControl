# Аудит безопасности — 2026-05

**Проект:** TelegramRemoteControl (Hub + BotService + Agent)
**Дата:** 2026-05-25
**Метод:** многоагентный статический аудит исходников (5 доменов: исполнение команд, authn/authz, файловая система, секреты/деплой, ввод бота)

> Предыдущий аудит — `docs/security-audit.md` (2026-01-30). Часть его пунктов уже
> закрыта (добавлен `ApiKeyMiddleware`, проверка `X-Hub-Key`, `FixedTimeEquals` на
> REST, TTL и хеширование pairing-кодов). Этот документ — актуальное состояние.

## Модель угроз и допущения

- **Agent** по умолчанию ставится как служба под **LocalSystem** (`install-service.bat`,
  `AgentSettings.ShellRunAs="System"`), поэтому любая исполненная команда идёт под SYSTEM.
- **By design** (не баги, не чиним без отдельного запроса): произвольный shell через
  `/cmd` и `/powershell`; полный доступ к ФС при пустом `FileRootPath`; доверие Hub к
  `UserId` из запроса (BotService — доверенная граница, вызывает Hub общим `X-Api-Key`).
- **Инфраструктурное** (зависит от топологии деплоя, чиним отдельно): внутренние хопы
  по HTTP, root-SSH в CI. Документировано ниже как рекомендации.

---

## CRITICAL

### C1. Fail-open авторизация Hub при незаданном ключе
`Hub/Middleware/ApiKeyMiddleware.cs:24-28`, `Hub/Hubs/AgentHub.cs:37`
Если `HubSettings:ApiKey` / `X-Hub-Key` пуст (дефолт в обоих compose-файлах) — весь
`/api/*` и регистрация агентов проходят **без аутентификации**, только warning в логах.
Незаконфигуренный деплой полностью открыт сети. **→ чиним: fail-closed.**

### C2. Произвольная запись файлов через upload (обход sandbox)
`Agent/Execution/Executors/FileUploadExecutor.cs:21-50`
Каталог назначения берётся из `command.Arguments` и **не проходит через PathValidator**
даже когда `FileRootPath` задан. `/upload C:\...\Startup` → запись пейлоада куда угодно
(персистентность, подмена EXE, `authorized_keys`). **→ чиним: валидация пути + лимит размера.**

### C3. Командная инъекция в AiChatExecutor
`Agent/Execution/Executors/AiChatExecutor.cs:52`
Строка `cmd /c type "{tempFile}" | "{CliPath}" {args}` интерполирует `CliPath`, `Model`,
`sessionId` (настраиваются юзером через `/aiconfig` без валидации). Значение вида
`claude" & calc.exe & "` → выполнение произвольной команды как SYSTEM.
**→ чиним: ProcessStartInfo + ArgumentList + stdin, без cmd-строки.**

---

## HIGH

### H1. Confirm — универсальный диспетчер команд + отсутствие ревалидации
`BotService/Callbacks/Impl/ConfirmCallbackHandler.cs:22-84`
`confirm:<commandId>[:<args>]` парсится прямо из клиентского `callback_data` и резолвит
**любую** команду через `FindById` (не только `IConfirmableCommand`), передавая `args` как
`ctx.Arguments`. `KillCommand.ExecuteConfirmedAsync` не ревалидирует PID → `confirm:kill:4`
убивает произвольный процесс. **→ чиним: дозволять только confirmable-команды + ревалидация PID.**

> Примечание: возможность послать `confirm:shutdown` без UX-подтверждения для *уже
> авторизованного* пользователя не является повышением привилегий (он и так может
> `/shutdown`). Полноценная server-side pending-action таблица с nonce — улучшение
> дизайна, вне scope «явных багов».

### H2. Миграция БД авторизует всех старых пользователей
`Hub/Data/HubDbContext.cs:425`
`EnsureUsersColumnsAsync` добавляет `IsAuthorized INTEGER NOT NULL DEFAULT 1` при
апгрейде — против `DEFAULT 0` при создании (строка 65). Все исторические (непроверенные)
пользователи становятся авторизованными. **→ чиним: DEFAULT 0.**

### H3. Произвольное чтение файлов/каталогов (by-design при пустом root)
`Agent/Execution/Executors/FileDownloadExecutor.cs:23`, `FilePreviewExecutor.cs:24`,
`FileListExecutor.cs:25`, `DrivesExecutor.cs:9`
При пустом `FileRootPath` читается весь диск (SAM, appsettings с токенами, SSH-ключи).
Это by-design, но при **заданном** root проверки должны быть надёжны — см. H4.

### H4. Слабости PathValidator (обход sandbox при заданном root)
`Agent/Helpers/PathValidator.cs:42`
`Path.GetFullPath` **не резолвит** symlink/NTFS junction → junction внутри root, ведущий
наружу, проходит `StartsWith` и читается. **→ чиним: резолвить реальный путь.**

---

## MEDIUM

- **M1. SendResponse spoofing:** `Hub/Hubs/AgentHub.cs:139` — `PendingCommandStore` ключуется
  только по `RequestId`, без привязки к соединению агента → подключённый агент может
  подделать ответ на чужую команду. **→ чиним если безопасно (привязка к connection).**
- **M2. Non-constant-time сравнение Hub-ключа:** `Hub/Hubs/AgentHub.cs:41` (`!=`) против
  `FixedTimeEquals` на REST. **→ чиним.**
- **M3. Нет rate limiting в боте** (`BotHandler`), каждый апдейт дёргает Hub. *(вне scope)*
- **M4. Markdown-инъекция** через имена устройств/файлов/AI-ответы. *(вне scope, объёмно)*
- **M5. ServiceActionExecutor** управляет любой службой без allow-list. *(вне scope)*
- **M6. Brute-force pairing** ограничен только per-IP, обходится ротацией IP. *(вне scope)*

## LOW

- **L1.** Нет лимита размера upload (disk exhaustion) — чиним вместе с C2.
- **L2.** Предсказуемые/расшариваемые temp-пути (`ScreenRecordExecutor.cs:52`, TOCTOU). *(вне scope)*
- **L3.** Wildcard-версии зависимостей (`Version="8.0.*"`). *(вне scope)*
- **L4.** `_notifiedAbout` HashSet растёт без ограничений. *(вне scope)*

---

## Инфраструктурные рекомендации (требуют решения по топологии деплоя)

- **Транспорт:** Hub↔Agent↔Bot ходят по HTTP (`docker-compose.yml:26`, `AgentSettings.cs:5`,
  `Dockerfile.hub`). API-ключи, токены, скриншоты, вывод команд — в plaintext. TLS только
  на edge (Caddy). Рекомендация: TLS на внутренних хопах либо явная фиксация топологии.
- **CI:** `.github/workflows/deploy.yml:14-20` — деплой под `root` по SSH на захардкоженный
  IP, ссылается на отсутствующий в репозитории `docker-compose.traefik.yml`. Рекомендация:
  non-root пользователь, OIDC/least-priv, закоммитить referenced compose.
- **Секреты на диске:** AI-ключи/токены в plaintext рядом с бинарником
  (`AgentSetupWizard.cs:79`, `AiSettings.cs:15`). Рекомендация: DPAPI/keyring.

---

## Что в порядке

- Реальные секреты в репозитории не закоммичены; `.gitignore` адекватен.
- Pairing-коды — CSPRNG + SHA-256, с TTL.
- PowerShell использует `-EncodedCommand` (нейтрализует metachar-инъекцию).
- REST API-ключ сравнивается через `FixedTimeEquals`.
- Токены/ключи нигде не логируются. SQL параметризован.

---

## Статус ремедиации (этот заход)

Исправлено в коммите на ветке `claude/nice-johnson-PKB5a`:

| ID | Статус | Что сделано |
|----|--------|-------------|
| C1 | ✅ Fixed | `ApiKeyMiddleware` и `AgentHub.OnConnectedAsync` теперь fail-closed: при незаданном ключе запрос/коннект отклоняется (401/Abort), кроме `ASPNETCORE_ENVIRONMENT=Development` (с громким warning). |
| C2 | ✅ Fixed | `FileUploadExecutor` пропускает каталог и финальный путь через `PathValidator.Normalize`, отклоняет выход за root; добавлен лимит размера (= `FileMaxDownloadBytes`/45 МБ). |
| C3 | ✅ Fixed | `AiChatExecutor` запускает CLI напрямую через `ProcessStartInfo.ArgumentList` + stdin; cmd-строка и интерполяция `CliPath`/`Model`/`sessionId` устранены. |
| H1 | ✅ Fixed | `ConfirmCallbackHandler` дозволяет только `IConfirmableCommand` (убран универсальный диспетч); `KillCommand.ExecuteConfirmedAsync` ревалидирует PID против `ProcessCache` выбранного устройства. |
| H2 | ✅ Fixed | Миграция `IsAuthorized` → `DEFAULT 0`. |
| H4 | ✅ Fixed | `PathValidator` резолвит реальный путь (symlink/junction) через `ResolveLinkTarget`, в т.ч. для несуществующих целей (ближайший существующий предок). |
| M2 | ✅ Fixed | Сравнение `X-Hub-Key` переведено на `CryptographicOperations.FixedTimeEquals`. |
| M1 | ⏸ Deferred | SendResponse binding требует хранить целевой `AgentId` при диспатче в `CommandsController`/`BroadcastController` — вне scope этого захода. Предложенный фикс описан выше. |

Сборка локально не выполнялась (.NET SDK отсутствует в окружении); изменения выверены статически по сигнатурам и ссылкам.

By-design (произвольный RCE через `/cmd`, full-FS при пустом root) и инфраструктура (TLS на внутренних хопах, CI) — **не трогали** по согласованию.
