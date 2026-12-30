# Автоинструментация через `[Trace]`

[English](README.md) · [Русский](README.ru.md) · [Документация](../../README.ru.md)

Объяви метод `partial`, помести на него `[Trace]` и перенеси тело в метод `…Core`. Генератор выпустит
обёртку, вычислит стабильный id и зарегистрирует имя и категорию.

## Было и стало

Вручную:

```csharp
public sealed class OrderService
{
    public async Task<Order> GetAsync(int id)
    {
        await using var _ = Tracer.ScopeAsync(Ids.OrderGet);
        return await _repository.LoadAsync(id).ConfigureAwait(false);
    }
}
```

Через генератор:

```csharp
using EmberTrace.Abstractions.Attributes;

public sealed partial class OrderService
{
    [Trace]
    public partial Task<Order> GetAsync(int id);

    private async Task<Order> GetAsyncCore(int id)
    {
        return await _repository.LoadAsync(id).ConfigureAwait(false);
    }
}
```

Каталог id исчезает, асинхронный scope больше нельзя забыть или не дождаться, а `[Trace]` виден в
сигнатуре, а не закопан в теле.

## Соглашение `…Core`

Каждому `[Trace] partial` методу нужен метод с тем же именем плюс суффикс `Core`, с теми же
параметрами, теми же `ref`/`out`/`in` и тем же возвращаемым типом. Содержащий тип и все внешние типы
должны быть `partial`.

У обобщённого метода core обязан использовать **те же имена типовых параметров**: сопоставление идёт по
отрендеренным сигнатурам, поэтому `T PickCore<T>(T value)` подходит к `T Pick<T>(T value)`, а
`T PickCore<TItem>(TItem value)` — нет.

## Что генерируется

Синхронные методы получают обычный scope — `Tracer.Scope` и так возвращает инертный scope, когда сессия
не запущена, поэтому отдельный быстрый путь не нужен:

```csharp
public partial int Sum(int a, int b)
{
    using var __emberTraceScope = global::EmberTrace.Tracer.Scope(160062063);
    return this.SumCore(a, b);
}
```

Обёртка вызывает `Core` на исходном экземпляре. Это важно для изменяемых структур.
При выключенной записи она сразу возвращает результат вызова.

```csharp
public partial global::System.Threading.Tasks.Task<int> GetAsync(int id)
{
    if (!global::EmberTrace.Tracer.IsRunning)
        return this.GetAsyncCore(id);

    var __emberTraceScope = global::EmberTrace.Tracer.ScopeAsync(814080860);
    try
    {
        return __emberTraceScope.Track(this.GetAsyncCore(id));
    }
    catch
    {
        __emberTraceScope.DisposeAsync().GetAwaiter().GetResult();
        throw;
    }
}
```

![Сгенерированная обёртка: синхронный и асинхронный `[Trace]`-методы `OrderService` из `obj/`](../../assets/auto-instrumentation-generated-code.png)

## Имена, категории и id

- Имя по умолчанию — `TypeName.MethodName`, то есть `OrderService.GetAsync`.
- Категория разрешается в порядке: `[Trace(Category = "…")]`, `[TraceCategory]` на методе,
  `[TraceCategory]` на содержащем типе с обходом наружу по вложенным типам.
- Id — это FNV-1a от разрешённого имени, тот же хеш, что использует `Tracer.Id(name)`, поэтому
  `Tracer.Id("OrderService.GetAsync")` в рантайме адресует ровно тот scope, который выпустил генератор.
- `[Trace("checkout")]` задаёт имя, которое никогда не сдвинется. `[Trace(Id = 4100)]` фиксирует id явно.

Трассируемые методы попадают в тот же каталог, что и `[assembly: TraceId]` и размеченные поля
`const int`, поэтому на сборку выпускается один провайдер метаданных, а `ETG001` покрывает все
источники id сразу.

## Перегрузки

Две трассируемые перегрузки иначе делили бы имя и, значит, id. Если у типа больше одного трассируемого
метода с одним именем, каждый из них уточняется списком параметров: `OrderService.GetAsync(int)`,
`OrderService.GetAsync<T>(string, int)`.

Следствие стоит проговорить прямо: **добавление второй перегрузки переименовывает — и переопределяет id
— первой**. Там, где id обязан пережить рефакторинг, ставьте `[Trace("…")]`.

## Завершение операции

Если `Core` выбрасывает исключение до возврата задачи, вызывающий код получает его синхронно.
Обёртка возвращает исходный `Task`, сохраняя отмену и все ошибки `Task.WhenAll`.
Для незавершённого `ValueTask` она один раз вызывает `AsTask()`. Родительский контекст
восстанавливается сразу. Закрытие области выполняется при завершении операции и может
отстать от продолжения вызывающего кода, если планировщик поставил его в очередь.

## Неподдерживаемые формы

| Форма | Диагностика |
|-------|-------------|
| `[Trace]` на методе, который не является `partial` объявлением без реализации | `ETG010` |
| Нет члена `…Core` с совместимой сигнатурой | `ETG011` |
| `ref`-возвраты, параметры `ref`/`out`/`in` или `ref struct` у async-методов, `readonly` async-члены, `unsafe`-методы, члены интерфейсов, `IAsyncEnumerable<T>` | `ETG012` |
| Содержащий или внешний тип не `partial` | `ETG013` |
| `[Trace]` на классе без однозначного интерфейса | `ETG014` |
| Член интерфейса неподдерживаемой формы проксируется декоратором без трассировки | `ETG015` (info) |
| Декоратор не может сохранить контракт. Проверьте вложенность, выбранный интерфейс, совпадающие члены базовых интерфейсов, статические абстрактные члены и свойства с init. | `ETG016` |

`IAsyncEnumerable<T>` отложен, а не отвергнут навсегда: scope там охватывал бы весь перебор, а не вызов,
и это отдельное семантическое решение.

## DI-декоратор

`[Trace]` на **классе** генерирует `TracedX : IX`, который оборачивает каждый трассируемый член
интерфейса, вместо разметки метод за методом:

```csharp
using EmberTrace.Abstractions.Attributes;

[Trace]
[TraceCategory("Inventory")]
public partial class InventoryService : IInventoryService
{
    public int Available => 100;

    public int Reserve(int quantity) => quantity;

    public Task<int> ReserveAsync(int quantity) => Task.FromResult(quantity);
}
```

даёт в том же namespace и с той же доступностью, что и класс:

```csharp
public sealed class TracedInventoryService : global::Acme.IInventoryService
{
    private readonly global::Acme.IInventoryService _inner;

    public TracedInventoryService(global::Acme.IInventoryService inner)
    {
        _inner = inner;
    }

    public int Reserve(int quantity)
    {
        using var __emberTraceScope = global::EmberTrace.Tracer.Scope(1404967604);
        return this._inner.Reserve(quantity);
    }

    public int Available { get => _inner.Available; }
}
```

Декоратор удобнее, когда инструментировать нужно сервис целиком на его границе и он резолвится через DI.
Пометодный `[Trace]` лучше, когда важны только отдельные методы или когда нужны внутренние вызовы:
**декоратор видит только вызовы, идущие через интерфейс**, поэтому метод, который сервис вызывает у
самого себя, для него невидим. Это единственное, что пометодный стиль делает лучше.

Правила:

- Интерфейс — единственный напрямую реализованный, не считая `IDisposable` и `IAsyncDisposable`, либо
  указанный в `[Trace(Interface = typeof(IX))]`. Всё остальное — `ETG014`.
- Члены, унаследованные интерфейсом, тоже реализуются. `Dispose` и `DisposeAsync` никогда не
  трассируются: если класс освобождаемый, декоратор тоже освобождаемый и пробрасывает освобождение,
  поэтому контейнер, владеющий декоратором, освобождает и сервис за ним.
- Имена scope используют имя **класса** — `InventoryService.Reserve`, а не имя интерфейса, поэтому один
  класс можно инструментировать любым из двух способов, не получая два разных имени для одного метода.
- Свойства, события и индексаторы проксируются без scope. Члены неподдерживаемой формы проксируются без
  трассировки и сообщаются как `ETG015` (info).
- Обобщённый интерфейс даёт обобщённый декоратор вместе с ограничениями.
- `AddTracedInventoryService(this IServiceCollection services, ServiceLifetime lifetime)` выпускается
  **только если** `Microsoft.Extensions.DependencyInjection.IServiceCollection` есть в компиляции —
  генератор не может добавить ссылку на пакет за вас. Он регистрирует декоратор под интерфейсом и
  создаёт конкретный сервис через `ActivatorUtilities.CreateInstance`, так что constructor injection
  продолжает работать, а нетрассируемый экземпляр в контейнер не попадает.

## Миграция существующего кода — `ETA004`

Анализатор предлагает преобразование в подходящем `partial`-типе, когда аргумент области —
ненулевая целочисленная константа и код ниже не использует переменную области.
Исправление сохраняет идентификатор в полностью квалифицированном атрибуте
`[global::EmberTrace.Abstractions.Attributes.TraceAttribute(Id = 42)]` и переносит тело в `Core`.

Для измерения накладных расходов используйте `HotPathBenchmarks` в Release на целевой машине.
Сравнивайте прогоны с одинаковой конфигурацией записи.

## См. также

- [Генератор и TraceId (метаданные)](../../reference/source-generator/README.ru.md)
- [Roslyn-анализаторы](../../reference/roslyn-analyzers/README.ru.md)
- [Использование и API](../usage/README.ru.md)
