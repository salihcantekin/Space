using Space.Abstraction.Registry.Dispatchers;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Space.Abstraction.Exceptions;
using Space.Abstraction.Extensions;

namespace Space.Abstraction.Registry;

public class NotificationRegistry(INotificationDispatcher notificationDispatcher)
{
    private readonly Dictionary<Type, NotificationListeners> listenersByType = [];
    private bool isSealed = false;

    private readonly INotificationDispatcher defaultDispatcher = notificationDispatcher ?? new SequentialNotificationDispatcher();

    private readonly bool defaultIsSequential = notificationDispatcher is SequentialNotificationDispatcher || notificationDispatcher is null;
    private readonly bool defaultIsParallel = notificationDispatcher is ParallelNotificationDispatcher;

    public void RegisterNotification<TRequest>(Func<NotificationContext<TRequest>, ValueTask> handler)
    {
        if (handler is null)
            throw new NotificationHandlerNullException(typeof(TRequest), string.Empty);

        if (isSealed)
            throw new NotificationRegistrySealedException();

        if (!listenersByType.TryGetValue(typeof(TRequest), out var listeners))
        {
            listeners = new NotificationListeners<TRequest>(this);
            listenersByType[typeof(TRequest)] = listeners;
        }

        ((NotificationListeners<TRequest>)listeners).Add(handler);
    }

    public void CompleteRegistration()
    {
        isSealed = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask DispatchNotification<TRequest>(NotificationContext<TRequest> ctx)
        => Dispatch(ctx, null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask DispatchNotification<TRequest>(NotificationContext<TRequest> ctx, NotificationDispatchType dispatchType)
        => Dispatch(ctx, dispatchType);

    /// <summary>
    /// Runs the listeners of the event's runtime type, then the listeners of the type it was published as.
    /// </summary>
    /// <param name="ctx">Context typed as the event was published.</param>
    /// <param name="dispatchType">Per-call override; null uses the configured dispatcher.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ValueTask Dispatch<TRequest>(NotificationContext<TRequest> ctx, NotificationDispatchType? dispatchType)
    {
        if (!isSealed)
            throw new NotificationRegistryNotSealedException();

        var publishedType = typeof(TRequest);
        listenersByType.TryGetValue(publishedType, out var listeners);

        if (!typeof(TRequest).IsValueType && ctx.Request is { } request && request.GetType() != publishedType)
            return DispatchByRuntimeType(request, listeners, ctx, dispatchType);

        return listeners is null
            ? default
            : ((NotificationListeners<TRequest>)listeners).Dispatch(ctx, dispatchType);
    }

    // Kept out of Dispatch so that publishing an event as its own type stays fast
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ValueTask DispatchByRuntimeType<TRequest>(object request, NotificationListeners published,
        NotificationContext<TRequest> ctx, NotificationDispatchType? dispatchType)
    {
        var declared = (NotificationListeners<TRequest>)published;

        if (!listenersByType.TryGetValue(request.GetType(), out var runtime))
            return declared?.Dispatch(ctx, dispatchType) ?? default;

        if (declared is null)
            return runtime.Dispatch(request, ctx.ServiceProvider, ctx.Space, ctx.CancellationToken, dispatchType);

        var isParallel = dispatchType is null ? defaultIsParallel : dispatchType == NotificationDispatchType.Parallel;

        return isParallel
            ? DispatchBothParallel(request, runtime, declared, ctx, dispatchType)
            : DispatchBothSequential(request, runtime, declared, ctx, dispatchType);
    }

    private static async ValueTask DispatchBothSequential<TRequest>(object request, NotificationListeners runtime,
        NotificationListeners<TRequest> declared, NotificationContext<TRequest> ctx, NotificationDispatchType? dispatchType)
    {
        await runtime.Dispatch(request, ctx.ServiceProvider, ctx.Space, ctx.CancellationToken, dispatchType).ConfigureAwait(false);
        await declared.Dispatch(ctx, dispatchType).ConfigureAwait(false);
    }

    // Both groups always start and are always awaited, also when a listener of the other group fails
    private static async ValueTask DispatchBothParallel<TRequest>(object request, NotificationListeners runtime,
        NotificationListeners<TRequest> declared, NotificationContext<TRequest> ctx, NotificationDispatchType? dispatchType)
    {
        var first = DispatchRuntime();

        try
        {
            await declared.Dispatch(ctx, dispatchType).ConfigureAwait(false);
        }
        finally
        {
            await first.ConfigureAwait(false);
        }

        // async so that a synchronous exception is reported when awaited
        async ValueTask DispatchRuntime()
            => await runtime.Dispatch(request, ctx.ServiceProvider, ctx.Space, ctx.CancellationToken, dispatchType).ConfigureAwait(false);
    }

    /// <summary>
    /// Listeners of one event type, callable when only the runtime type of the event is known.
    /// </summary>
    private abstract class NotificationListeners
    {
        internal abstract ValueTask Dispatch(object request, IServiceProvider serviceProvider, ISpace space,
            CancellationToken ct, NotificationDispatchType? dispatchType);
    }

    private sealed class NotificationListeners<TRequest>(NotificationRegistry registry) : NotificationListeners
    {
        private Func<NotificationContext<TRequest>, ValueTask>[] handlers = [];

        // Only called during registration
        internal void Add(Func<NotificationContext<TRequest>, ValueTask> handler)
            => handlers = [.. handlers, handler];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ValueTask Dispatch(NotificationContext<TRequest> ctx, NotificationDispatchType? dispatchType)
        {
            if (dispatchType is null)
            {
                if (registry.defaultIsSequential)
                    return DispatchSequential(handlers, ctx);
                if (registry.defaultIsParallel)
                    return DispatchParallel(handlers, ctx);

                return registry.defaultDispatcher.DispatchAsync(handlers, ctx);
            }

            return dispatchType == NotificationDispatchType.Sequential
                ? DispatchSequential(handlers, ctx)
                : DispatchParallel(handlers, ctx);
        }

        internal override ValueTask Dispatch(object request, IServiceProvider serviceProvider, ISpace space,
            CancellationToken ct, NotificationDispatchType? dispatchType)
        {
            var ctx = NotificationContext<TRequest>.Create(serviceProvider, (TRequest)request, space, ct);
            return Dispatch(ctx, dispatchType).AwaitAndReturnNotificationInvoke(ctx);
        }
    }

    private static ValueTask DispatchSequential<TRequest>(Func<NotificationContext<TRequest>, ValueTask>[] handlers, NotificationContext<TRequest> ctx)
    {
        for (int i = 0; i < handlers.Length; i++)
        {
            var vt = handlers[i](ctx);
            if (!vt.IsCompletedSuccessfully)
            {
                return Await(handlers, ctx, i, vt);
            }
        }
        return default;

        static async ValueTask Await(Func<NotificationContext<TRequest>, ValueTask>[] hs, NotificationContext<TRequest> c, int startIndex, ValueTask pending)
        {
            await pending.ConfigureAwait(false);
            for (int j = startIndex + 1; j < hs.Length; j++)
            {
                var vt2 = hs[j](c);
                if (!vt2.IsCompletedSuccessfully)
                    await vt2.ConfigureAwait(false);
            }
        }
    }

    private static ValueTask DispatchParallel<TRequest>(Func<NotificationContext<TRequest>, ValueTask>[] handlers, NotificationContext<TRequest> ctx)
    {
        List<ValueTask> pending = null;
        for (int i = 0; i < handlers.Length; i++)
        {
            ValueTask vt;
            try
            {
                vt = handlers[i](ctx);
            }
            catch (Exception ex)
            {
                // Handled like an asynchronous failure, so the other listeners still run
                vt = new ValueTask(Task.FromException(ex));
            }

            if (!vt.IsCompletedSuccessfully)
            {
                (pending ??= new List<ValueTask>(handlers.Length - i)).Add(vt);
            }
        }

        if (pending is null || pending.Count == 0)
            return default;

        return AwaitAll(pending);

        // Waits for every listener before reporting the first failure: they share the scope and the context
        static async ValueTask AwaitAll(List<ValueTask> list)
        {
            ExceptionDispatchInfo failure = null;

            for (int i = 0; i < list.Count; i++)
            {
                try
                {
                    await list[i].ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failure ??= ExceptionDispatchInfo.Capture(ex);
                }
            }

            failure?.Throw();
        }
    }
}
