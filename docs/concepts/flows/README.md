# Flow and async

[English](README.md) · [Русский](README.ru.md) · [Documentation](../../README.md)

**Flow** is a link between pieces of work that do not happen in the same call stack:
- different threads
- `Task.Run`
- continuations after `await`

In Chrome Trace/Perfetto, a flow is usually displayed as an "arrow" or a connected event chain.

![Flow diagram: FlowId creation and propagation across async and threads](../../assets/flows-propagation.png)

## FlowHandle

```csharp
var flow = Tracer.FlowStartNewHandle(Ids.JobFlow);
try
{
    flow.Step();
    DoWork();

    await Task.Delay(10);
    flow.Step();
}
finally
{
    flow.End();
}
```

Use `FlowHandle` when you want to keep one chain object and add steps as execution progresses.

## FlowScope

```csharp
using var flow = Tracer.Flow(Ids.JobFlow);
flow.Step();
```

`FlowScope` automatically completes the flow in `Dispose()`. You can get a `FlowHandle` via `ToHandle()`
if you need to pass the chain between threads.

## Explicit `flowId`

Pass the id yourself when it has to travel through your own code.

```csharp
var flowId = Tracer.NewFlowId();

Tracer.FlowStart(Ids.JobFlow, flowId);
try
{
    Stage();
    Tracer.FlowStep(Ids.JobFlow, flowId);
    Stage();
}
finally
{
    Tracer.FlowEnd(Ids.JobFlow, flowId);
}
```

## Activity.Current

If `Activity.Current` is used, you can link a flow to the current trace id:

```csharp
Tracer.FlowFromActivityCurrent(Ids.JobFlow);
```

## Practical rules

- Always close a flow (`End`), otherwise the chain will look "broken" in visualization.
- Flow is a **link**, not a duration. Duration is represented by `Scope`.
- A good use case: link "request accepted" -> "queued" -> "processed" -> "responded".
- A flow point does not need a synchronous scope around it. Inside one, the arrow attaches to the scope;
  outside, the export adds a zero-duration marker slice for the arrow to attach to.

## See also

- [Export](../../guides/export/README.md)
- [Usage and API](../../guides/usage/README.md)
