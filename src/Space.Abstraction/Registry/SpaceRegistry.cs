using Microsoft.Extensions.DependencyInjection;
using Space.Abstraction.Registry.Dispatchers;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Space.Abstraction;

namespace Space.Abstraction.Registry;

public partial class SpaceRegistry
{
    private static int nextRegistryId;
    internal int RegistryId { get; }

    private readonly IServiceProvider serviceProvider;
    private readonly HandlerRegistry handlerRegistry;
    private readonly NotificationRegistry notificationRegistry;
    private readonly INotificationDispatcher notificationDispatcher;
    private readonly ModuleFactory moduleFactory;

    // Records the lifetime used when registering handlers (set by DI generator)
    private ServiceLifetime handlerLifetime = ServiceLifetime.Scoped;
    public ServiceLifetime HandlerLifetime
    {
        get => handlerLifetime;
        set
        {
            handlerLifetime = value;
            // Propagate to handler registry for specialization decisions
            handlerRegistry.HandlerLifetime = value;
        }
    }

    public SpaceRegistry(IServiceProvider serviceProvider)
    {
        this.serviceProvider = serviceProvider;
        RegistryId = Interlocked.Increment(ref nextRegistryId);

        notificationDispatcher = serviceProvider.GetService<INotificationDispatcher>() ?? new SequentialNotificationDispatcher();
        notificationRegistry = new NotificationRegistry(notificationDispatcher);
        handlerRegistry = new HandlerRegistry(serviceProvider);
        moduleFactory = serviceProvider.GetRequiredService<ModuleFactory>();

        CurrentRegistry = this; // make available for fast object dispatch
    }

    public void RegisterPipeline<TRequest, TResponse>(string handlerName, PipelineConfig pipelineConfig,
        PipelineInvoker<TRequest, TResponse> pipeline)
    {
        handlerRegistry.RegisterPipeline(handlerName, pipelineConfig, pipeline);
    }

    public void RegisterGlobalPipeline<TRequest, TResponse>(GlobalPipelineConfig config, PipelineInvoker<TRequest, TResponse> invoker)
    {
        handlerRegistry.RegisterGlobalPipeline(config, invoker);
    }

    /// <summary>
    /// Adds the global pipelines of an assembly. Call before registering the handlers they apply to.
    /// </summary>
    public void RegisterGlobalPipelineSource(IGlobalPipelineSource source)
        => handlerRegistry.RegisterGlobalPipelineSource(source);

    public void RegisterHandler<TRequest, TResponse>(
        HandlerInvoker<TRequest, TResponse> handler,
        string name = "",
        IEnumerable<(PipelineConfig config, PipelineInvoker<TRequest, TResponse> invoker)> pipelines = null,
        LightHandlerInvoker<TRequest, TResponse> lightInvoker = null)
    {
        handlerRegistry.RegisterHandler(handler, name, pipelines, lightInvoker);
    }

    /// <summary>
    /// Register a pipeline-free handler using the optimized LightHandlerEntry.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RegisterLightHandler<TRequest, TResponse>(
        HandlerInvoker<TRequest, TResponse> handler,
        string name,
        LightHandlerInvoker<TRequest, TResponse> lightInvoker)
    {
        handlerRegistry.RegisterLightHandler(handler, name, lightInvoker);
    }

    /// <summary>
    /// Register a handler with exactly one pipeline using SinglePipelineEntry.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RegisterSinglePipelineHandler<TRequest, TResponse>(
        HandlerInvoker<TRequest, TResponse> handler,
        string name,
        PipelineInvoker<TRequest, TResponse> pipeline)
    {
        handlerRegistry.RegisterSinglePipelineHandler(handler, name, pipeline);
    }

    /// <summary>
    /// Register a handler with exactly two pipelines using TwoPipelinesEntry.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RegisterTwoPipelinesHandler<TRequest, TResponse>(
        HandlerInvoker<TRequest, TResponse> handler,
        string name,
        PipelineInvoker<TRequest, TResponse> pipeline1,
        PipelineInvoker<TRequest, TResponse> pipeline2)
    {
        handlerRegistry.RegisterTwoPipelinesHandler(handler, name, pipeline1, pipeline2);
    }

    /// <summary>
    /// Register a handler with exactly three pipelines using ThreePipelinesEntry.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RegisterThreePipelinesHandler<TRequest, TResponse>(
        HandlerInvoker<TRequest, TResponse> handler,
        string name,
        PipelineInvoker<TRequest, TResponse> pipeline1,
        PipelineInvoker<TRequest, TResponse> pipeline2,
        PipelineInvoker<TRequest, TResponse> pipeline3)
    {
        handlerRegistry.RegisterThreePipelinesHandler(handler, name, pipeline1, pipeline2, pipeline3);
    }

    public void RegisterModule<TRequest, TResponse>(string moduleName, string handlerName = "", string profileName = "")
    {
        var moduleType = serviceProvider.GetKeyedService<Type>(moduleName);
        var masterClass = serviceProvider.GetService(moduleType);

        int order = 0;

        if (masterClass is SpaceModule module)
        {
            order = module.PipelineOrder;
        }

        handlerRegistry.RegisterPipeline<TRequest, TResponse>(handlerName, new PipelineConfig(order),
            (ctx, next) => moduleFactory.Invoke<TRequest, TResponse>(moduleName, profileName, ctx, next));
    }

    /// <summary>
    /// Register a handler with both handler pipelines and global pipelines.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RegisterHandlerWithGlobalPipelines<TRequest, TResponse>(
        HandlerInvoker<TRequest, TResponse> handler,
        string name,
        IEnumerable<(PipelineConfig config, PipelineInvoker<TRequest, TResponse> invoker)> pipelines,
        IEnumerable<(GlobalPipelineConfig config, PipelineInvoker<TRequest, TResponse> invoker)> globalPipelines)
    {
        handlerRegistry.RegisterHandlerWithGlobalPipelines(handler, name, pipelines, globalPipelines);
    }

    // Lightweight handler entry access for fast path
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetHandlerEntry<TRequest, TResponse>(string name, out HandlerEntry<TRequest, TResponse> entry)
        => handlerRegistry.TryGetHandlerEntry<TRequest, TResponse>(name, out entry);

    // Expose wrapper for runtime type handler entry lookup to optimize object Send path
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetHandlerEntryByRuntimeType(Type requestType, Type responseType, string name, out object entryObj)
        => handlerRegistry.TryGetHandlerEntryByRuntimeType(requestType, responseType, name, out entryObj);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<TResponse> DispatchHandler<TRequest, TResponse>(IServiceProvider execProvider, HandlerContext<TRequest> ctx, string name = "")
        => handlerRegistry.DispatchHandler<TRequest, TResponse>(execProvider, ctx, name);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<TResponse> DispatchHandler<TRequest, TResponse>(HandlerContext<TRequest> ctx, string name = "")
        => handlerRegistry.DispatchHandler<TRequest, TResponse>(ctx.ServiceProvider, ctx, name);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<object> DispatchHandler(object request, string name = "", CancellationToken ct = default)
        => handlerRegistry.DispatchHandler(request, name, ct);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<object> DispatchHandler(object request, string name, IServiceProvider execProvider, CancellationToken ct = default)
        => handlerRegistry.DispatchHandler(request, name, execProvider, ct);

    // New overload for object dispatch that includes response type for unique resolution
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask<object> DispatchHandler(object request, string name, Type responseType, IServiceProvider execProvider, CancellationToken ct = default)
        => handlerRegistry.DispatchHandler(request, name, responseType, execProvider, ct);

    // Notifications (unnamed)
    public void RegisterNotification<TRequest>(Func<NotificationContext<TRequest>, ValueTask> handler)
        => notificationRegistry.RegisterNotification(handler);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask DispatchNotification<TRequest>(NotificationContext<TRequest> ctx)
        => notificationRegistry.DispatchNotification(ctx);

    // Per-call override
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask DispatchNotification<TRequest>(NotificationContext<TRequest> ctx, NotificationDispatchType dispatchType)
        => notificationRegistry.DispatchNotification(ctx, dispatchType);

    // Fast notification dispatch wrappers (avoid reflection in Space)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask FastDispatchNotification<TRequest>(NotificationContext<TRequest> ctx)
        => notificationRegistry.FastDispatch(ctx);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ValueTask FastDispatchNotification<TRequest>(NotificationContext<TRequest> ctx, NotificationDispatchType dispatchType)
        => notificationRegistry.FastDispatch(ctx, dispatchType);

    public void CompleteRegistration()
    {
        handlerRegistry.CompleteRegistration();
        notificationRegistry.CompleteRegistration();
    }

    internal interface IObjectHandlerEntry
    {
        ValueTask<object> InvokeObject(HandlerContextStruct handlerContext);
    }

    // Legacy struct kept for compatibility - new code uses PipelineContainers.cs structs
    internal struct PipelineContainer<TRequest, TResponse>(PipelineConfig pipelineConfig, Func<PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, ValueTask<TResponse>> pipelineHandler)
    {
        internal PipelineConfig PipelineConfig { get; set; } = pipelineConfig;
        internal Func<PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, ValueTask<TResponse>> PipelineHandler { get; set; } = pipelineHandler;
    }

    internal static (Type, string) GenerateKey(Type requestType, string name = null)
        => (requestType, name ?? string.Empty);

    internal static (Type, string) GenerateKey<TRequest>(string name = null)
        => GenerateKey(typeof(TRequest), name);

    // New overloads including response type for handler uniqueness
    internal static (Type, string, Type) GenerateKey(Type requestType, string name, Type responseType)
        => (requestType, name ?? string.Empty, responseType);

    internal static (Type, string, Type) GenerateKey<TRequest, TResponse>(string name = null)
        => GenerateKey(typeof(TRequest), name, typeof(TResponse));

    internal static SpaceRegistry CurrentRegistry; // for fast object dispatch
}