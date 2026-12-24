using Microsoft.Extensions.ObjectPool;
using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Space.Abstraction.Context;

public static class PipelineContextPool<TRequest>
{
    private const int MaxRetained = 1024; // standardized with HandlerContextPool
    private static readonly DefaultObjectPool<PipelineContext<TRequest>> pool =
        new(new PipelineContextPooledObjectPolicy<TRequest>(), maximumRetained: MaxRetained);

    [ThreadStatic]
    private static PipelineContext<TRequest> threadSlot; // single-thread fast path

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PipelineContext<TRequest> Get(TRequest request, IServiceProvider serviceProvider, ISpace space, CancellationToken cancellationToken)
    {
        // Fast thread-local reuse (avoids pool hit & lock-free path inside pool)
        var ctx = threadSlot;
        if (ctx != null)
        {
            threadSlot = null; // consume
        }
        else
        {
            ctx = pool.Get();
        }
        ctx.Initialize(request, serviceProvider, space, cancellationToken);
        return ctx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Return(PipelineContext<TRequest> ctx)
    {
        // Drop the request and its service provider now, not on the next use: a context waiting in the pool would keep
        // the whole DI scope of a finished request alive.
        ctx.Initialize(default, null, null, default);

        // Try place back into thread slot, otherwise pool
        if (threadSlot == null)
        {
            threadSlot = ctx;
            return;
        }
        pool.Return(ctx);
    }
}

public sealed class PipelineContextPooledObjectPolicy<TRequest> : PooledObjectPolicy<PipelineContext<TRequest>>
{
    public override PipelineContext<TRequest> Create() => new();

    public override bool Return(PipelineContext<TRequest> obj) => true; // always keep
}