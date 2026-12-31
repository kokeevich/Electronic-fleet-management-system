# Локальный API автопарка

Для Windows нужны .NET 10 SDK, среда .NET 8 Desktop, SQL Server LocalDB и sqlcmd. Команды выполняются в PowerShell из корня репозитория.

[Заявки на ремонт, роли и примеры запросов](repairs.md)

## Подготовка

Только при первой установке на пустой экземпляр загрузите демонстрационные данные.

```powershell
sqllocaldb create FleetPortfolio -s
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -f 65001 -i docs/database-install.sql
```

Для новой базы и при переходе с P0 примените скрипты 001, 002, 003 и 004 по порядку. Повторное выполнение сохраняет данные. Сервер не применяет изменения схемы автоматически.

```powershell
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetPortfolioDemo -f 65001 -i docs/api/sql/001-user-access.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetPortfolioDemo -f 65001 -i docs/api/sql/002-repair-requests.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetPortfolioDemo -f 65001 -i docs/api/sql/003-request-chat.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetPortfolioDemo -f 65001 -i docs/api/sql/004-direct.sql
```

## Запуск

Для браузера нужен доверенный сертификат разработки localhost. Если он отсутствует, используйте `dotnet dev-certs https`. Настройка доверия через `dotnet dev-certs https --trust` требует отдельного решения владельца ПК.

```powershell
$env:ConnectionStrings__Fleet = 'Server=(localdb)\FleetPortfolio;Database=FleetPortfolioDemo;Integrated Security=True;TrustServerCertificate=True'
dotnet run --project src/FleetManagement.Api --urls https://localhost:7187
```

Для проверки на ПК доступен [мобильный просмотр](https://localhost:7187/phone.html) с выбором ширины 360, 390 или 412 пикселей. Откройте [кабинет](https://localhost:7187/) и войдите под одной из демонстрационных учётных записей из README. Для второго сотрудника используйте отдельный профиль или приватное окно. Если установлено несколько сертификатов localhost, в Development можно задать переменную Fleet__LocalCertificate с отпечатком действующего доверенного сертификата из личного хранилища текущего пользователя.

Проверка P3 в двух сеансах браузера на FleetP1Tests прошла на ширинах 360, 768 и 1366 пикселей. Диспетчер нашёл автомобиль, создал заявку и назначил механика. Механик принял и завершил работу. При конфликте версии диспетчер обновил карточку. События статуса и [чат заявки](chat.md) обновляются через SignalR.

GET /internal/live проверяет процесс, GET /internal/ready проверяет доступность таблиц транспорта, пользователей и заявок. Оба маршрута только для локальных запросов. Не публикуйте их через прокси. Временный маршрут /internal/vehicles удалён.

## Сеанс

1. Получите GET /api/auth/csrf. Сохраните cookie и поле token.
2. Отправьте POST /api/auth/login с JSON `{"login":"…","password":"…"}` и заголовком X-CSRF-Token. Разрешено 8 обращений к входу в минуту с одного IP.
3. GET /api/auth/me возвращает userId, fullName и role. После смены пользователя заново получите CSRF-токен для любых изменений.
4. POST /api/auth/logout с новым X-CSRF-Token отзывает сеанс и возвращает 204.

Cookie __Host-Fleet требует HTTPS, HttpOnly и SameSite Strict. Срок сеанса 30 минут без продления. Сеансы хранятся в памяти одного процесса. После рестарта нужен новый вход. API проверяет роль, блокировку и версию записи Users при каждом запросе. Любое обновление строки пользователя отзывает старые сеансы. IsBlocked действует в API. Исторический WPF подключается к SQL напрямую и эту колонку не проверяет.

## Реестры

Все четыре роли читают общие реестры. Для списков действуют page (от 1 до 100000) и size (от 1 до 100, по умолчанию 20). Ответ содержит page, size, total, items.

| GET | Параметры и результат |
| --- | --- |
| /api/vehicles | search по номеру, марке, модели и VIN, фильтры status, brand, year |
| /api/vehicles/{id} | Карточка |
| /api/vehicles/{id}/history | Закрепления, документы и работы выбранного автомобиля |
| /api/drivers | Водители |
| /api/assignments | vehicleId, driverId |
| /api/documents | vehicleId, driverId |
| /api/maintenance | vehicleId |
| /api/notifications | Массив уведомлений текущей роли с индивидуальными отметками прочтения. Наблюдателю запрещён |

Ошибки возвращаются в формате Problem Details. 400 означает ошибку параметров или CSRF, 401 — отсутствие действующего сеанса либо неверные данные входа, 403 — недостаточно прав, 404 — объект отсутствует, 409 — попытка войти при активном сеансе, 429 — лимит входов, 503 — недоступность сервиса.

## Тесты

Обычный `dotnet test -c Release` пропускает сценарии, требующие SQL Server. Для полного прогона подготовьте отдельную FleetP1Tests. Следующие команды установки нужны один раз.

```powershell
New-Item -ItemType Directory -Force artifacts | Out-Null
(Get-Content docs/database-install.sql -Raw -Encoding UTF8).Replace('FleetPortfolioDemo','FleetP1Tests') | Set-Content artifacts/p1tests.sql -Encoding UTF8
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -f 65001 -i artifacts/p1tests.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetP1Tests -f 65001 -i docs/api/sql/001-user-access.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetP1Tests -f 65001 -i docs/api/sql/002-repair-requests.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetP1Tests -f 65001 -i docs/api/sql/003-request-chat.sql
sqlcmd -S '(localdb)\FleetPortfolio' -E -b -d FleetP1Tests -f 65001 -i docs/api/sql/004-direct.sql
```

Полный прогон создаёт временные учётные записи со случайными паролями только в FleetP1Tests и удаляет их после проверки.

```powershell
$env:FLEET_SQL_TESTS = '1'
dotnet test -c Release
```

## Архитектура

Core содержит модели и правила VehicleData на .NET 8. Data использует EF Core 10. WPF, его тесты и утилита миграции собирают общий FleetDbContext с EF Core 9. Дополнительная конфигурация WebAccess применяется в Data. Общие правила входа, прав и уведомлений находятся в src/Shared. Только старые проекты читают connection.txt.
