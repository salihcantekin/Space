using GlobalPipelines.SharedLib;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Contracts;

namespace GlobalPipelines.FeatureLib;

public record LightReq(List<string> Trace) : IRequest<string>, ITraced;
public record OnePipelineReq(List<string> Trace) : IRequest<string>, ITraced;
public record TwoPipelinesReq(List<string> Trace) : IRequest<string>, ITraced;
public record ThreePipelinesReq(List<string> Trace) : IRequest<string>, ITraced;
public record VoidReq(List<string> Trace) : ITraced;
public record UntracedReq(List<string> Log) : IRequest<string>;

public class FeatureHandlers
{
    [Handle]
    public ValueTask<string> Exact(HandlerContext<ExactReq> ctx) => Done(ctx.Request.Trace);

    [Handle]
    public ValueTask<string> Light(HandlerContext<LightReq> ctx) => Done(ctx.Request.Trace);

    [Handle(Name = "one")]
    public ValueTask<string> One(HandlerContext<OnePipelineReq> ctx) => Done(ctx.Request.Trace);

    [Pipeline("one")]
    public ValueTask<string> OneA(PipelineContext<OnePipelineReq> ctx, PipelineDelegate<OnePipelineReq, string> next)
        => Step(ctx, next, "own A");

    [Handle(Name = "two")]
    public ValueTask<string> Two(HandlerContext<TwoPipelinesReq> ctx) => Done(ctx.Request.Trace);

    [Pipeline("two", Order = 1)]
    public ValueTask<string> TwoA(PipelineContext<TwoPipelinesReq> ctx, PipelineDelegate<TwoPipelinesReq, string> next)
        => Step(ctx, next, "own A");

    [Pipeline("two", Order = 2)]
    public ValueTask<string> TwoB(PipelineContext<TwoPipelinesReq> ctx, PipelineDelegate<TwoPipelinesReq, string> next)
        => Step(ctx, next, "own B");

    [Handle(Name = "three")]
    public ValueTask<string> Three(HandlerContext<ThreePipelinesReq> ctx) => Done(ctx.Request.Trace);

    [Pipeline("three", Order = 1)]
    public ValueTask<string> ThreeA(PipelineContext<ThreePipelinesReq> ctx, PipelineDelegate<ThreePipelinesReq, string> next)
        => Step(ctx, next, "own A");

    [Pipeline("three", Order = 2)]
    public ValueTask<string> ThreeB(PipelineContext<ThreePipelinesReq> ctx, PipelineDelegate<ThreePipelinesReq, string> next)
        => Step(ctx, next, "own B");

    [Pipeline("three", Order = 3)]
    public ValueTask<string> ThreeC(PipelineContext<ThreePipelinesReq> ctx, PipelineDelegate<ThreePipelinesReq, string> next)
        => Step(ctx, next, "own C");

    [Handle]
    public async Task Void(HandlerContext<VoidReq> ctx) => await Done(ctx.Request.Trace);

    [Handle]
    public ValueTask<string> Untraced(HandlerContext<UntracedReq> ctx) => Done(ctx.Request.Log);

    // Declared next to the handlers: must run once, not once per discovery path
    [GlobalPipeline(Order = 30)]
    public ValueTask<TResponse> Local<TRequest, TResponse>(PipelineContext<TRequest> ctx, PipelineDelegate<TRequest, TResponse> next)
        where TRequest : ITraced
    {
        ctx.Request.Trace.Add("feature");
        return next(ctx);
    }

    private static ValueTask<string> Done(List<string> trace)
    {
        trace.Add("handler");
        return new("ok");
    }

    private static ValueTask<string> Step<TRequest>(PipelineContext<TRequest> ctx, PipelineDelegate<TRequest, string> next, string step)
        where TRequest : ITraced
    {
        ctx.Request.Trace.Add(step);
        return next(ctx);
    }
}
