using Microsoft.Extensions.DependencyInjection;
using Space.Abstraction;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Contracts;
using Space.DependencyInjection;

namespace Space.Tests.Lifetime;

[TestClass]
public class SpaceLifetimeTests
{
    public sealed class ScopeProbe
    {
        public Guid Id { get; } = Guid.NewGuid();
        public List<Guid> Seen { get; } = [];
    }

    // What a handler observed: the scoped service it was given and the ISpace on its context
    public sealed record Observed(Guid ScopeId, ISpace ContextSpace);

    public record LightReq : IRequest<Observed>;
    public record PipedReq : IRequest<Observed>;
    public record NestedReq : IRequest<Observed>;
    public record InjectedReq : IRequest<Observed>;
    public record NamedReq : IRequest<Observed>;
    public record SlowReq(TaskCompletionSource Gate) : IRequest<Observed>;
    public record PublishingReq : IRequest<Observed>;
    public readonly record struct StructReq(int Id);
    public record ScopeEvent;

    // Dependencies are resolved on use: other tests in this assembly create every handler without registering them
    public class LifetimeHandlers(IServiceProvider services)
    {
        private ScopeProbe Probe => services.GetRequiredService<ScopeProbe>();

        [Handle]
        public ValueTask<Observed> Light(HandlerContext<LightReq> ctx) => new(new Observed(Probe.Id, ctx.Space));

        [Handle]
        public ValueTask<Observed> Piped(HandlerContext<PipedReq> ctx) => new(new Observed(Probe.Id, ctx.Space));

        [Pipeline]
        public ValueTask<Observed> Pipe(PipelineContext<PipedReq> ctx, PipelineDelegate<PipedReq, Observed> next)
        {
            Assert.IsNotNull(ctx.Space);
            return next(ctx);
        }

        [Handle]
        public ValueTask<Observed> Nested(HandlerContext<NestedReq> ctx) => ctx.Space.Send<PipedReq, Observed>(new PipedReq());

        [Handle(Name = "lifetime-named")]
        public ValueTask<Observed> Named(HandlerContext<NamedReq> ctx) => new(new Observed(Probe.Id, ctx.Space));

        [Handle]
        public ValueTask<Observed> Struct(HandlerContext<StructReq> ctx) => new(new Observed(Probe.Id, ctx.Space));

        [Handle]
        public async ValueTask<Observed> Slow(HandlerContext<SlowReq> ctx)
        {
            await ctx.Request.Gate.Task;
            return new Observed(ctx.ServiceProvider.GetRequiredService<ScopeProbe>().Id, ctx.Space);
        }

        [Handle]
        public async ValueTask<Observed> Publishing(HandlerContext<PublishingReq> ctx)
        {
            await ctx.Space.Publish(new ScopeEvent());
            return new Observed(Probe.Id, ctx.Space);
        }

        [Notification]
        public ValueTask OnScopeEvent(NotificationContext<ScopeEvent> ctx)
        {
            Assert.IsNotNull(ctx.Space);
            Probe.Seen.Add(Probe.Id);
            return default;
        }
    }

    public class InjectingHandler(IServiceProvider services)
    {
        [Handle]
        public ValueTask<Observed> Injected(HandlerContext<InjectedReq> ctx) => services.GetRequiredService<ISpace>().Send<LightReq, Observed>(new LightReq());
    }

    private static ServiceProvider Build(Action<SpaceOptions> configure, bool validateScopes = true)
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopeProbe>();
        services.AddSpace(configure);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = validateScopes });
    }

    private static ServiceProvider BuildScoped(ServiceLifetime handlerLifetime = ServiceLifetime.Scoped)
        => Build(opt =>
        {
            opt.ServiceLifetime = handlerLifetime;
            opt.SpaceLifetime = ServiceLifetime.Scoped;
        });

    private static async Task<Observed[]> SendAll(ISpace space) =>
    [
        await space.Send<LightReq, Observed>(new LightReq()),
        await space.Send<PipedReq, Observed>(new PipedReq()),
        await space.Send<NestedReq, Observed>(new NestedReq()),
        await space.Send<InjectedReq, Observed>(new InjectedReq()),
        await space.Send<NamedReq, Observed>(new NamedReq(), "lifetime-named"),
        await space.Send<StructReq, Observed>(new StructReq(1)),
        await space.Send((IRequest<Observed>)new PipedReq()),
        await space.Send<Observed>((object)new PipedReq()),
        await space.Send<Observed>((object)new LightReq()),
    ];

    [TestMethod]
    [DataRow(ServiceLifetime.Scoped)]
    [DataRow(ServiceLifetime.Transient)]
    public async Task ScopedSpace_EverySend_UsesCallerScope(ServiceLifetime handlerLifetime)
    {
        using var provider = BuildScoped(handlerLifetime);

        for (var i = 0; i < 2; i++)
        {
            using var scope = provider.CreateScope();
            var space = scope.ServiceProvider.GetRequiredService<ISpace>();
            var expected = scope.ServiceProvider.GetRequiredService<ScopeProbe>().Id;

            foreach (var seen in await SendAll(space))
            {
                Assert.AreEqual(expected, seen.ScopeId);
                Assert.AreSame(space, seen.ContextSpace);
            }
        }
    }

    [TestMethod]
    public async Task ScopedSpace_Publish_UsesCallerScope()
    {
        using var provider = BuildScoped();
        using var scope = provider.CreateScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpace>();
        var probe = scope.ServiceProvider.GetRequiredService<ScopeProbe>();

        await space.Publish(new ScopeEvent());
        await space.Publish(new ScopeEvent(), NotificationDispatchType.Parallel);
        await space.Send<PublishingReq, Observed>(new PublishingReq());

        CollectionAssert.AreEqual(new[] { probe.Id, probe.Id, probe.Id }, probe.Seen);
    }

    [TestMethod]
    public async Task ScopedSpace_InterleavedAsyncHandlers_KeepTheirOwnContext()
    {
        using var provider = BuildScoped();
        using var scopeA = provider.CreateScope();
        using var scopeB = provider.CreateScope();
        var spaceA = scopeA.ServiceProvider.GetRequiredService<ISpace>();
        var spaceB = scopeB.ServiceProvider.GetRequiredService<ISpace>();
        var gate = new TaskCompletionSource();

        // Both start on this thread and are suspended at the same time
        var first = spaceA.Send<SlowReq, Observed>(new SlowReq(gate));
        var second = spaceB.Send<SlowReq, Observed>(new SlowReq(gate));
        gate.SetResult();

        var a = await first;
        var b = await second;

        Assert.AreSame(spaceA, a.ContextSpace);
        Assert.AreSame(spaceB, b.ContextSpace);
        Assert.AreEqual(scopeA.ServiceProvider.GetRequiredService<ScopeProbe>().Id, a.ScopeId);
        Assert.AreEqual(scopeB.ServiceProvider.GetRequiredService<ScopeProbe>().Id, b.ScopeId);
    }

    [TestMethod]
    public async Task ScopedSpace_DoesNotDisposeCallerScope()
    {
        using var provider = BuildScoped();
        using var scope = provider.CreateScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpace>();

        await space.Send<PipedReq, Observed>(new PipedReq());
        await space.Publish(new ScopeEvent());

        // Throws ObjectDisposedException if the scope was disposed by the calls above
        Assert.IsNotNull(scope.ServiceProvider.GetRequiredService<ScopeProbe>());
        Assert.AreSame(space, scope.ServiceProvider.GetRequiredService<ISpace>());
    }

    [TestMethod]
    public async Task DefaultSpace_IsSingleton_AndOpensScopePerCall()
    {
        using var provider = Build(null);
        using var scope = provider.CreateScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpace>();
        var caller = scope.ServiceProvider.GetRequiredService<ScopeProbe>().Id;

        Assert.AreSame(provider.GetRequiredService<ISpace>(), space);

        var results = await SendAll(space);

        CollectionAssert.AllItemsAreUnique(results.Select(r => r.ScopeId).Append(caller).ToArray());
    }

    [TestMethod]
    public async Task ContextSpace_BelongsToTheProviderThatDispatched()
    {
        using var first = Build(null);
        using var second = Build(null);

        foreach (var provider in new[] { first, second })
        {
            var space = provider.GetRequiredService<ISpace>();

            foreach (var seen in await SendAll(space))
                Assert.AreSame(space, seen.ContextSpace);
        }
    }
}
