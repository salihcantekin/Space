using GlobalPipelines.FeatureLib;
using GlobalPipelines.SharedLib;
using Microsoft.Extensions.DependencyInjection;
using Space.Abstraction;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Contracts;
using Space.Abstraction.Modules.Retry;
using Space.DependencyInjection;

namespace Space.Tests.GlobalPipeline;

/// <summary>
/// This project is the root. SharedLib and FeatureLib are referenced libraries with their own handlers and global pipelines.
/// </summary>
[TestClass]
public class CrossProjectGlobalPipelineTests
{
    public record RootReq(List<string> Trace) : IRequest<string>, ITraced;
    public record RetriedReq(List<string> Trace) : IRequest<string>, ITraced;

    public class RootHandlers
    {
        [GlobalPipeline(Order = 5)]
        public ValueTask<TResponse> Root<TRequest, TResponse>(PipelineContext<TRequest> ctx, PipelineDelegate<TRequest, TResponse> next)
            where TRequest : ITraced
        {
            ctx.Request.Trace.Add("root");
            return next(ctx);
        }

        [Handle]
        public ValueTask<string> Handle(HandlerContext<RootReq> ctx)
        {
            ctx.Request.Trace.Add("handler");
            return new("ok");
        }

        [Handle]
        [RetryModule(RetryCount = 2, DelayMilliseconds = 1)]
        public async ValueTask<string> Retried(HandlerContext<RetriedReq> ctx)
        {
            await Task.Yield();
            ctx.Request.Trace.Add("handler");

            return ctx.Request.Trace.Count(t => t == "handler") < 2
                ? throw new InvalidOperationException("first attempt")
                : "ok";
        }
    }

    private static ServiceProvider Build(ServiceLifetime lifetime)
    {
        var services = new ServiceCollection();
        services.AddSpace(opt => opt.ServiceLifetime = lifetime);
        return services.BuildServiceProvider();
    }

    private static async Task AssertTrace<TRequest>(ServiceLifetime lifetime, Func<List<string>, TRequest> create, string name, params string[] expected)
        where TRequest : class, IRequest<string>
    {
        using var provider = Build(lifetime);
        List<string> trace = [];

        var result = await provider.GetRequiredService<ISpace>().Send<TRequest, string>(create(trace), name);

        Assert.AreEqual("ok", result);
        CollectionAssert.AreEqual(expected, trace, string.Join(", ", trace));
    }

    [TestMethod]
    [DataRow(ServiceLifetime.Scoped)]
    [DataRow(ServiceLifetime.Singleton)]
    public async Task LibraryHandlers_GetGlobalPipelinesOfRootAndOtherLibraries(ServiceLifetime lifetime)
    {
        await AssertTrace(lifetime, t => new LightReq(t), null, "root", "shared", "feature", "unnamed", "handler");
        await AssertTrace(lifetime, t => new ExactReq(t), null, "root", "shared", "shared exact", "feature", "unnamed", "handler");
    }

    [TestMethod]
    [DataRow(ServiceLifetime.Scoped)]
    [DataRow(ServiceLifetime.Singleton)]
    public async Task LibraryHandlers_KeepTheirOwnPipelinesInOrder(ServiceLifetime lifetime)
    {
        await AssertTrace(lifetime, t => new OnePipelineReq(t), "one", "root", "shared", "feature", "unnamed", "own A", "handler");
        await AssertTrace(lifetime, t => new TwoPipelinesReq(t), "two", "root", "shared", "feature", "unnamed", "own A", "own B", "handler");
        await AssertTrace(lifetime, t => new ThreePipelinesReq(t), "three", "root", "shared", "feature", "unnamed", "own A", "own B", "own C", "handler");
    }

    [TestMethod]
    public async Task RootHandlers_GetGlobalPipelinesOfLibraries()
        => await AssertTrace(ServiceLifetime.Scoped, t => new RootReq(t), null, "root", "shared", "feature", "unnamed", "handler");

    [TestMethod]
    public async Task VoidLikeHandlers_GetGlobalPipelines()
    {
        using var provider = Build(ServiceLifetime.Scoped);
        List<string> trace = [];

        await provider.GetRequiredService<ISpace>().Send(new VoidReq(trace));

        CollectionAssert.AreEqual(new[] { "root", "shared", "feature", "unnamed", "handler" }, trace);
    }

    [TestMethod]
    public async Task ConstrainedPipelines_SkipHandlersThatDoNotSatisfyThem()
        => await AssertTrace(ServiceLifetime.Scoped, t => new UntracedReq(t), null, "handler");

    [TestMethod]
    public async Task HandlerModules_StillRunWithGlobalPipelines()
        => await AssertTrace(ServiceLifetime.Scoped, t => new RetriedReq(t), null, "root", "shared", "feature", "unnamed", "handler", "handler");
}
