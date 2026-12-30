# Интеграция с хостингом (ASP.NET Core)

[English](README.md) · [Русский](README.ru.md) · [Документация](../../README.ru.md)

`EmberTrace.Extensions.Hosting` превращает flight recorder из того, что нужно писать кодом, в то, что
достаточно настроить: сессия живёт столько же, сколько хост, каждый запрос становится scope'ом и flow,
а защищённый endpoint отдаёт последние N секунд файлом.

```bash
dotnet add package EmberTrace.Extensions.Hosting
```

Пакет объявляет framework-reference на `Microsoft.AspNetCore.App`, поэтому его место — в веб-приложениях.
Worker service тоже может его использовать, но тогда ему потребуется рантайм ASP.NET Core.

## Подключение

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEmberTrace();

var app = builder.Build();

app.UseRouting();
app.UseEmberTrace();
app.MapEmberTraceDump();

app.Run();
```

`UseEmberTrace()` вызывается **после** `UseRouting()`. Именно роутинг привязывает endpoint к запросу, а
endpoint — источник шаблона маршрута. Если поставить middleware раньше, он продолжит работать, но каждый
запрос будет записан как `HTTP GET`, а не как `GET /orders/{id}`.

`AddEmberTrace()` биндит секцию `EmberTrace`, регистрирует recorder и hosted service и валидирует
конфигурацию на старте. Альтернативные формы:

```csharp
builder.Services.AddEmberTrace(options => options.MaxRetentionWindow = TimeSpan.FromSeconds(60));
builder.Services.AddEmberTrace("Tracing");
builder.Services.AddEmberTrace(builder.Configuration.GetSection("Tracing"));
```

## Конфигурация

```json
{
  "EmberTrace": {
    "Enabled": true,
    "ChunkCapacity": 4096,
    "MaxTotalEvents": 0,
    "MaxTotalChunks": 1024,
    "MaxRetentionWindow": "00:00:30",
    "OverflowPolicy": "DropOldest",
    "EnableRuntimeMetadata": true,
    "RuntimeCounters": "Gc, Memory",
    "RuntimeCounterInterval": "00:00:00.050",
    "SampleEveryNGlobal": 0,
    "MaxEventsPerSecond": 0,
    "EnabledCategories": [],
    "DisabledCategories": [],
    "ShutdownDumpDirectory": null,
    "Requests": {
      "Enabled": true,
      "UseRoutePattern": true,
      "RecordFlow": true,
      "Category": "Http",
      "MaxTrackedRoutes": 1024,
      "IgnoredPaths": [ "/health", "/healthz", "/embertrace" ]
    },
    "Dump": {
      "Enabled": false,
      "Path": "/embertrace/dump",
      "ApiKey": null,
      "AuthorizationPolicy": null,
      "RestrictToLoopback": true,
      "AllowAnonymous": false,
      "Window": "00:00:10",
      "MaxWindow": "00:05:00",
      "FileNamePrefix": "embertrace"
    },
    "SlowRequests": {
      "Enabled": false,
      "Threshold": "00:00:01",
      "Window": "00:00:10",
      "Cooldown": "00:01:00",
      "Directory": null
    }
  }
}
```

Значения по умолчанию — это значения flight recorder: `DropOldest` с окном удержания в 30 секунд и
ограничением в 1024 чанка. `MaxRetentionWindow` работает только с `DropOldest`; любая другая политика не
проходит валидацию на старте и даёт понятное сообщение вместо исключения из `Tracer.Start`.

Значения по умолчанию ограничивают рекордер `1024 × 4096` событиями — около 4,2 млн событий, 134 МБ.

Категории настраиваются по имени и хешируются в идентификаторы так же, как это делает `Tracer.CategoryId`,
поэтому `"EnabledCategories": [ "Http" ]` записывает запросы и ничего больше.

## Что записывает middleware

Для каждого запроса, не попавшего в `IgnoredPaths` и не адресованного `Path` эндпоинта дампа:

- асинхронный scope с именем `"{METHOD} {шаблон маршрута}"`, например `GET /orders/{id}`; количество
  идентификаторов ограничено `MaxTrackedRoutes`, и после достижения лимита новые маршруты схлопываются
  в `HTTP {METHOD}`;
- flow, который начинается до пайплайна и заканчивается после него. Если `Activity.Current` — это W3C
  activity, идентификатор flow выводится из её trace id, поэтому один и тот же flow id идентифицирует
  этот запрос во всех сервисах, участвовавших в распределённой трассировке.
  В Perfetto оба конца видны как маркеры нулевой длительности с именем запроса на потоках, которые
  начали и завершили запрос, со стрелкой между ними.

Идентификатор flow публикуется в запросе:

```csharp
using EmberTrace.Extensions.Hosting.Http;

app.MapGet("/orders/{id:int}", async (int id, HttpContext context) =>
{
    var flowId = context.GetEmberTraceFlowId();
    await Task.Run(() =>
    {
        Tracer.FlowStep(Tracer.Id("Orders.Background"), flowId);
    });

    return Results.Ok(id);
});
```

![Дамп `format=chrome` в Perfetto: scope'ы запросов, `Orders.Load`, медленный `Orders.Slow` и runtime-счётчики](../../assets/hosting-request-dump.png)

## Endpoint для дампа

`MapEmberTraceDump()` публикует `GET /embertrace/dump`. Он **выключен по умолчанию** и не позволит себя
включить без защиты: если `Dump:Enabled` выставлен, конфигурация обязана содержать `ApiKey`,
`AuthorizationPolicy`, `RestrictToLoopback` (значение по умолчанию) или явный `AllowAnonymous`.

```bash
curl -OJ "http://localhost:5080/embertrace/dump?window=10"
curl -H "X-EmberTrace-Key: $KEY" "http://localhost:5080/embertrace/dump?window=00:00:30&format=chrome" > trace.json
```

- `window` принимает секунды (`10`) или `TimeSpan` (`00:00:30`) и ограничивается значением
  `Dump:MaxWindow`. `window=0` означает «всё, что есть в буфере».
- `format` — это `ember` (по умолчанию, бинарный, читается через `TraceFormat.Read`), `chrome`
  (Chrome Trace JSON, открывается в Perfetto) или `collapsed` (collapsed stacks для speedscope и других
  просмотрщиков флейм-графов).
- Ответы содержат заголовки `X-EmberTrace-Events` и `X-EmberTrace-Dropped`.

Коды ответов: `404`, если endpoint выключен или вызывающая сторона не прошла ограничение по loopback —
endpoint не сообщает о своём существовании; `401` при отсутствующем или неверном ключе; `503`, если сессия
не запущена; `400` при неизвестном `format`.

За обратным прокси адрес сокета может принадлежать самому прокси. Настройте доверенные адреса прокси и обработку `X-Forwarded-For` до маршрута дампа. Оставшиеся заголовки `Forwarded` и `X-Forwarded-For` блокируют выдачу при включённом `RestrictToLoopback`. Для удалённого доступа задайте ключ или политику авторизации. После изменения `Path` или `AuthorizationPolicy` перезапустите приложение. До перезапуска маршрут вернёт 404.

Чтобы поставить его за собственную аутентификацию:

```json
"Dump": { "Enabled": true, "RestrictToLoopback": false, "AuthorizationPolicy": "Diagnostics" }
```

Политика применяется как endpoint convention — ровно так же, как это сделал бы
`RequireAuthorization("Diagnostics")`.

## Захват медленных запросов

С `SlowRequests:Enabled` запрос, который выполняется дольше `Threshold`, заставляет EmberTrace записать снапшот
flight recorder'а в `Directory` как `{prefix}-slow-{timestamp}.ember`. Снапшот охватывает последние `Window` и при
необходимости расширяется до начала запроса. Вытесненные и пропущенные события восстановить нельзя. `Window`, равный
нулю, берёт весь буфер. Запросы, завершившиеся исключением, тоже учитываются. Записанный захват открывает `Cooldown`
не короче одной миллисекунды, в течение которого следующие медленные запросы игнорируются, так что инцидент с
задержками даёт один файл, а не тысячи; захват, которому нечего было записать или который завершился ошибкой,
`Cooldown` не открывает. Захваты выполняются в пуле потоков по одному: медленный запрос не замедляется ещё больше,
ошибка записи логируется и никогда не выбрасывается, а корректная остановка хоста дожидается захвата, который уже
идёт. Запись запросов должна оставаться включённой.

## Жизненный цикл сессии

Hosted service запускает сессию при старте хоста и останавливает при его остановке. Если сессия уже
запущена — тестовым хостом, вторым хостом в том же процессе или кодом приложения, который сам вызвал
`Tracer.Start`, — EmberTrace логирует предупреждение, присоединяется к ней и **не** останавливает её при
выключении. Владение — это то, что решает, кто вызывает `Tracer.Stop`.

Задайте `ShutdownDumpDirectory`, чтобы финальная сессия записывалась туда как
`{prefix}-shutdown-{timestamp}.ember` во время штатной остановки. Ошибка записи логируется, но никогда не
выбрасывается наружу.

## См. также

- [Flight recorder (снапшоты на живой сессии)](../flight-recorder/README.ru.md)
- [Runtime-счётчики](../runtime-counters/README.ru.md)
- [Бинарный формат сессии (.ember)](../format/README.ru.md)
