# OpenTelemetry export

[English](README.md) · [Русский](README.ru.md) · [Документация](../../README.ru.md)

Пакет `EmberTrace.OpenTelemetry` позволяет конвертировать сессию EmberTrace в `Activity`‑спаны.

## Установка

```bash
dotnet add package EmberTrace.OpenTelemetry
```

## Пример

```csharp
using EmberTrace.OpenTelemetry;

var session = Tracer.Stop();
var spans = OpenTelemetryExport.CreateSpans(session);

foreach (var span in spans)
{
    Send(span);
}
```

## Опции

| Опция | Смысл |
| ----- | ----- |
| `IncludeFlowsAsLinks` | Добавлять flow как `ActivityLink`. |
| `IncludeThreadIdTag` | Добавлять тег `thread.id`. |
| `BaseUtc` | UTC-время начала сессии. См. ниже. |

`BaseUtc` по умолчанию берётся `TraceSession.StartedAtUtc`: для сессии его записывает
  `Tracer.Start`, а снапшот выводит своё из системных часов в момент среза, поэтому его спаны совпадают с логами,
  записанными в тот же момент. Значение сохраняется в `.ember`; только сессии без него откатываются к «сейчас минус
  длительность сессии».

## Примечания

- Экспорт не требует OpenTelemetry SDK; возвращаются обычные `Activity`.
- Внутри области точка flow создаёт ссылку на предыдущий отличный от неё спан этой цепочки. Точки вне областей и ссылки на себя пропускаются.
