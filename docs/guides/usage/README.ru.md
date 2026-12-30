# Использование и API

[English](README.md) · [Русский](README.ru.md) · [Документация](../../README.ru.md)

Эта страница — практический справочник по runtime API (`EmberTrace`) и типовым паттернам.

## Жизненный цикл

Одна сессия = один интервал между `Start()` и `Stop()`.

```csharp
Tracer.Start();

using (Tracer.Scope(Ids.App))
{
    Work();
}

var session = Tracer.Stop();
```

Примечания:
- вложенные `Scope` допускаются (получится call-tree)
- события собираются в **thread-local** буферы; тяжёлая обработка — после `Stop()`

## Scopes

### Sync: `Tracer.Scope(int id)`

`Scope` — `ref struct` (минимальный overhead). Его **нельзя** держать через `await`.

```csharp
using (Tracer.Scope(Ids.Cpu))
{
    CpuWork();
}
```

### Async: `Tracer.ScopeAsync(int id)`

```csharp
await using (Tracer.ScopeAsync(Ids.Io))
{
    await Task.Delay(10);
}
```

Async scope сопоставляется по собственной идентичности, а не по потоку, поэтому продолжение на другом потоке всё равно даёт корректную длительность. Вложенные scope — включая синхронные на worker-потоках — привязываются к нему как дети.

## Идентификаторы (TraceId)

EmberTrace работает с `int id`. Есть три удобных стратегии:

1) **Константы в коде** (самый явный вариант)

```csharp
static class Ids
{
    public const int App = 1000;
    public const int Io  = 2100;
}
```

2) **Стабильный id из строки** (когда не хочешь держать таблицу констант)

```csharp
var id = Tracer.Id("MySubsystem.Request");
using var _ = Tracer.Scope(id);
```

Не вызывайте `Tracer.Id` на каждый scope: он хэширует строку и ищет имя в реестре при каждом вызове. Создайте `TraceName`
один раз, в `static readonly` поле, и передавайте его в `Tracer.Scope`:

```csharp
private static readonly TraceName RequestTrace = new("MySubsystem.Request");

using var _ = Tracer.Scope(RequestTrace);
```

Категорию можно хешировать так же:

```csharp
var ioCategory = Tracer.CategoryId("IO");
```

3) **Метаданные через `[assembly: TraceId(...)]`** — для красивых имён/категорий в отчёте и экспорте
(см. [Генератор и метаданные](../../reference/source-generator/README.ru.md)).

![Пример кода: скриншот блока instrumentation (Scope + metadata)](../../assets/usage-instrumentation.png)

## Настройки сессии

```csharp
Tracer.Start(new SessionOptions
{
    ChunkCapacity = 128 * 1024,
    OverflowPolicy = OverflowPolicy.DropNew
});
```

| Настройка | Смысл |
| --------- | ----- |
| `ChunkCapacity` | Размер чанка событий в буфере потока. |
| `OverflowPolicy` | Что происходит при переполнении: `DropNew`, `DropOldest` или `StopSession`. |
| `MaxTotalEvents`, `MaxTotalChunks` | Лимиты на общий объём. |
| `MaxEventsPerSecond` | Лимит событий в секунду на поток-писатель. |
| `SampleEveryNGlobal`, `SampleEveryNById` | Sampling на всю сессию без глобальных блокировок. |
| `EnabledCategoryIds`, `DisabledCategoryIds` | Фильтрация категорий. |

Каждая настройка описана в [Настройках сессии](../../reference/session-options/README.ru.md).

## Session API

После остановки сессии:

| Член | Что возвращает |
| ---- | -------------- |
| `session.EventCount` | Общее число событий. |
| `session.EnumerateEvents()` | Сырые события, для своих инструментов. |
| `session.EnumerateEventsSorted()` | События в стабильном порядке: timestamp, поток, sequence. |
| `session.Process()` | Агрегаты для отчётов и аналитики. |

```csharp
var processed = session.Process();
```

## Метаданные

Метаданные нужны, чтобы id превращались в человекочитаемые имена/категории.

```csharp
var meta = Tracer.CreateMetadata();
```

Если подключён `EmberTrace.Generator`, метаданные из `[assembly: TraceId(...)]` будут
**автоматически зарегистрированы** при старте модуля (см. [генератор](../../reference/source-generator/README.ru.md)).

Для dev‑сценариев можно включить runtime‑метаданные: `EnableRuntimeMetadata = true`.
В этом режиме `Tracer.Id("Name")` автоматически регистрирует имя с категорией `Default`.

## Измерение коротких операций

Измеряйте накладные расходы на том же оборудовании, где выполняется исследуемый код. Например, если область стоит 50 нс, для операции длиной 1 мкс добавка составит около 5%. Сравните результаты с записью и без неё. Для коротких операций можно измерять целую пачку.

```csharp
private static readonly TraceName ParseBatch = new("Parse.Batch");

using (Tracer.Scope(ParseBatch))
{
    for (var i = 0; i < items.Length; i++)
        Parse(items[i]);
}
```

Для пачек одинаковой длины время на элемент равно `AverageMs / items.Length`. При разных размерах делите суммарную длительность на общее число элементов. Для оценки стоимости области используйте отдельную калибровочную сессию.

```csharp
var overhead = OverheadCalibration.Measure();

Console.WriteLine($"scope: {overhead.ScopeNs:F0} ns; wrap at least {overhead.MinBatchWorkNs(5):F0} ns of work per scope");
Console.WriteLine(TraceText.Write(session.Process(), includePercentiles: true, overhead: overhead));
```

`MinBatchWorkNs(5)` — работа, которую должен обернуть один scope, чтобы накладные расходы остались ниже 5%; `CorrectMs`
вычитает один scope из измеренной длительности; отчёт помечает scope'ы, медиана которых меньше 20 накладных расходов,
как `overhead-dominated`. Запускайте калибровку на той же машине и с теми же настройками, что и измеряемый код, при
остановленном трейсере.

## Практические рекомендации

- Инструментируй **крупные** участки горячего пути и внешние ожидания (IO/lock/await), а не каждую строку.
- Стабилизируй id: либо диапазоны констант, либо `Tracer.Id("...")` с фиксированными строками.
- Для `async` всегда используйте `ScopeAsync`, иначе компилятор/рантайм ограничат сценарий.

## См. также

- [Flow и async](../../concepts/flows/README.ru.md)
- [Экспорт](../export/README.ru.md)
- [Анализ и отчёты](../analysis/README.ru.md)
