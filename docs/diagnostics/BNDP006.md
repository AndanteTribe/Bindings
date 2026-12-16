# BNDP006: ViewModels must not reference Binder

English | [日本語](BNDP006.ja.md)

| Property | Value |
| --- | --- |
| Category | Bindings.Practices |
| Default severity | Error |
| Enabled by default | Yes |
| Code fix | None |

## Message

> ViewModel '{0}' directly references Bindings.Binder. Use IMvvmPublisher for publishing and manage the Binder outside the ViewModel.

## Cause

A ViewModel depends on the concrete `Bindings.Binder` component. A ViewModel can request a rebind or publish a message through `IMvvmPublisher`; the publisher may be a different implementation, such as `ScrollItemMvvmPublisher` for a virtual scroll item.

## Violation

```csharp
[ViewModel]
public partial class CounterViewModel
{
    [Required] private readonly Binder _binder;
    public System.Threading.Tasks.ValueTask RefreshAsync() => _binder.RunAsync();
}
```

## Fix

To refresh this ViewModel, use its generated `PublishRebindMessage()` helper. For a custom message, use the generated `Publish(message)` helper. Keep `Binder.Initialize()` and `Binder.RunAsync()` in the code that sets up the bindings.

```csharp
[ViewModel]
public partial class CounterViewModel
{
    public void Refresh() => PublishRebindMessage();
}
```

## Scope and exceptions

- Checks types annotated with `[ViewModel]` or implementing `IViewModel`, including inherited implementations, partial declarations, and nested helper types. Handwritten and generated code are both checked.
- Checks resolved types in declarations and expressions, including casts, type tests, aliases, arrays, generic arguments, and inferred call or indexer results. An unrelated type named `Binder` is allowed.
- The analyzer does not infer runtime types through reflection or data flow. A ViewModel using only `IMvvmPublisher` is allowed regardless of the concrete publisher supplied.

## Generation

Source generation continues.

[Diagnostic index](../../README.md#best-practice-diagnostics) · [Configuration](../../README.md#configuring-severity)
