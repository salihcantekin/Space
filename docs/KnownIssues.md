# Known Issues / Breaking Changes

- Behavior change (Global pipelines): `[GlobalPipeline]` methods now apply to handlers in every project of a multi-project solution. Earlier versions applied them only to handlers in the same project.
  - Module attributes such as `[RetryModule]` now also run on root project handlers that have a global pipeline. They were ignored before, so such handlers can start to retry or cache.
  - Migration: Upgrade the root project and all libraries together. In multi-project solutions, check that generic global pipelines are meant for all handlers, or limit them with a type constraint. See `GlobalPipelines.md`.

- Breaking (Packaging shift): The Space.SourceGenerator analyzer now ships with `Space.Abstraction`. `Space.DependencyInjection` only contains DI extensions and runtime implementations.
  - Migration: Add `Space.Abstraction` to EVERY project that uses Space attributes. For host/root projects that use DI, also reference `Space.DependencyInjection`. Remove any direct `Space.SourceGenerator` references.
  - Root aggregator project MUST reference BOTH packages. Satellite libraries typically only need `Space.Abstraction`.
  - Benefit: Compile-time generation works even without DI; DI is optional for libraries.

- Breaking (Multi-Project Root Aggregator): A new MSBuild property `<SpaceGenerateRootAggregator>` controls which project generates the root dependency injection aggregator (`DependencyInjectionExtensions.g.cs`). Other projects now generate lightweight `SpaceAssemblyRegistration_<Assembly>.g.cs` files. You MUST set this property to `true` in exactly one root project when using multiple handler class libraries. See `MultiProjectSetup.md`.
  - Migration: Add `<SpaceGenerateRootAggregator>true</SpaceGenerateRootAggregator>` to your host / composition root `.csproj`. Set `false` (or omit) in feature libraries.
  - Benefit: Enables discovery & registration of handlers/pipelines/modules/notifications across multiple assemblies without duplicate roots or manual DI wiring.

- Behavior change (Publish): `Publish` also runs the listeners of the event's runtime type. Earlier versions only ran the listeners of the type the event was published as. See `Notifications.md`.
  - Migration: If you publish the same event twice, once as its own type and once as an interface or base type, publish it once as the interface or base type. Otherwise its own listeners run twice.

- Fixed (failures): three cases where a failure was hidden or cleaned up too early.
  - A void-like handler that returned an already failed or canceled task was reported as successful. The exception now reaches the caller of `Send`.
  - Parallel `Publish` stopped waiting at the first failure and closed the scope under listeners that were still running. It now starts and waits for all listeners, then throws the first failure.
  - A handler that threw before returning a task left its scope undisposed.

- Fixed (memory): a handler, pipeline or notification context that went back to its pool kept the request and the whole DI scope of the finished call, such as its `DbContext`s, until the context was used again. After a busy moment this could hold hundreds of megabytes. A context is now emptied when it goes back.
  - Behavior change: `Request`, `ServiceProvider` and the other members of a context are empty once the call ended. Copy what you need while the handler runs; the context was never yours to keep, because the next call could already be using it.
  - This also shows in code that lets a handler or listener run on after its call has ended: a custom `INotificationDispatcher` that does not wait for its listeners, or a pipeline that gives up on `next` after a time limit. Such code now finds empty members instead of old ones.

- Breaking: `HandlerRegistry.Space` (static) is removed. Use `Space` on the handler, pipeline or notification context, or resolve `ISpace` from the service provider.

- Breaking: `ISpace.Send<TRequest, TResponse>` now requires `TRequest : IRequest<TResponse>`.
  - Migration:
    - If your request already implements `IRequest<TRes>`, nothing to change.
    - If not, either add `IRequest<TRes>` to your request type, or use `Send<TRes>(IRequest<TRes> request)` or `Send<TRes>(object request)` overloads.
  - Benefit: Better compile-time safety and discoverability.

- ~~Circular dependency in `ISpace` and `SpaceRegistry`: The first handler may observe a null `ISpace` (lazy) instance; it is populated on subsequent requests.~~ (Fixed: the context always carries the `ISpace` that dispatched the call.)
- ~~When using handler names, modules are applied to all handlers instead of only those with the attribute.~~ (Fixed)

Refer also to `MultiProjectSetup.md` for architectural details.
