using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Space.Abstraction.Registry;

/// <summary>
/// Gathers the global pipelines that apply to a handler of <typeparamref name="TRequest"/> and <typeparamref name="TResponse"/>.
/// </summary>
public sealed class GlobalPipelineCollector<TRequest, TResponse>
{
    private readonly IServiceProvider serviceProvider;
    private readonly bool isSingleton;

    internal List<(GlobalPipelineConfig config, PipelineInvoker<TRequest, TResponse> invoker)> Pipelines { get; } = [];

    internal GlobalPipelineCollector(IServiceProvider serviceProvider, bool isSingleton)
    {
        this.serviceProvider = serviceProvider;
        this.isSingleton = isSingleton;
    }

    /// <summary>
    /// Adds a pipeline that applies to every handler.
    /// </summary>
    public void Add<TPipeline>(int order, int executionStage,
        Func<TPipeline, PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, ValueTask<TResponse>> invoker)
    {
        Pipelines.Add((new GlobalPipelineConfig { Order = order, ExecutionStage = executionStage },
            SpaceRegistrationHelpers.CreatePipelineInvoker(serviceProvider, isSingleton, invoker)));
    }

    /// <summary>
    /// Adds a pipeline written for one request and response type. Ignored for other handlers.
    /// </summary>
    public void AddFor<TPipeline, TPipelineRequest, TPipelineResponse>(int order, int executionStage,
        Func<TPipeline, PipelineContext<TPipelineRequest>, PipelineDelegate<TPipelineRequest, TPipelineResponse>, ValueTask<TPipelineResponse>> invoker)
    {
        // The delegate has the wanted type only when both type pairs are the same
        if (invoker is Func<TPipeline, PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, ValueTask<TResponse>> matching)
            Add(order, executionStage, matching);
    }

    /// <summary>
    /// Adds a generic pipeline method that has type constraints. Ignored for handlers that do not satisfy them.
    /// </summary>
    public void AddConstrained<TPipeline>(int order, int executionStage, string methodName, bool isRequestTypeFirst)
    {
        var definition = typeof(TPipeline)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .First(m => m.Name == methodName
                        && m.IsGenericMethodDefinition
                        && m.GetGenericArguments().Length == 2
                        && m.IsDefined(typeof(GlobalPipelineAttribute), inherit: true));

        MethodInfo method;
        try
        {
            method = isRequestTypeFirst
                ? definition.MakeGenericMethod(typeof(TRequest), typeof(TResponse))
                : definition.MakeGenericMethod(typeof(TResponse), typeof(TRequest));
        }
        catch (ArgumentException)
        {
            return; // constraints are not satisfied
        }

        if (method.ReturnType == typeof(ValueTask<TResponse>))
        {
            Add(order, executionStage, CreateDelegate<TPipeline, ValueTask<TResponse>>(method));
            return;
        }

        var invoker = CreateDelegate<TPipeline, Task<TResponse>>(method);
        Add<TPipeline>(order, executionStage, (pipe, ctx, next) => SpaceGeneratorRuntimeHelpers.VT(invoker(pipe, ctx, next)));
    }

    private static Func<TPipeline, PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, TResult> CreateDelegate<TPipeline, TResult>(MethodInfo method)
        => (Func<TPipeline, PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, TResult>)method.CreateDelegate(
            typeof(Func<TPipeline, PipelineContext<TRequest>, PipelineDelegate<TRequest, TResponse>, TResult>));
}
