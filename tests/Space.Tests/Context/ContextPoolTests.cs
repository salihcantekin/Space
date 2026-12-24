using Microsoft.Extensions.DependencyInjection;
using Space.Abstraction;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.Abstraction.Contracts;
using Space.DependencyInjection;

namespace Space.Tests.Context;

[TestClass]
public class ContextPoolTests
{
    public sealed class Req;

    public sealed class KeepContext : IRequest<bool>
    {
        public HandlerContext<KeepContext> Used { get; set; }
    }

    public class KeepContextHandler
    {
        [Handle]
        public virtual ValueTask<bool> Handle(HandlerContext<KeepContext> ctx)
        {
            ctx.Request.Used = ctx;

            return ValueTask.FromResult(true);
        }
    }

    // The first context goes back to the slot of the thread and the second one to the pool behind it; both must let go.
    private const int Contexts = 2;

    [TestMethod]
    public void HandlerContext_InPool_DoesNotKeepRequestOrServices()
    {
        AssertReleased(
            services => HandlerContextPool<Req>.Get(new Req(), services, null, new CancellationToken(true)),
            HandlerContextPool<Req>.Return);
    }

    [TestMethod]
    public void PipelineContext_InPool_DoesNotKeepRequestOrServices()
    {
        AssertReleased(
            services => PipelineContextPool<Req>.Get(new Req(), services, null, new CancellationToken(true)),
            PipelineContextPool<Req>.Return);
    }

    [TestMethod]
    public void NotificationContext_InPool_DoesNotKeepRequestOrServices()
    {
        AssertReleased(
            services => NotificationContextPool<Req>.Get(new Req(), services, null, new CancellationToken(true)),
            NotificationContextPool<Req>.Return);
    }

    [TestMethod]
    public void PipelineContext_InPool_DoesNotKeepItems()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var context = PipelineContextPool<Req>.Get(new Req(), services, null, default);
        context.SetItem("key", "value");

        PipelineContextPool<Req>.Return(context);

        Assert.IsNull(context.GetItem("key"));
    }

    [TestMethod]
    public async Task HandlerWithoutPipelines_AfterSend_DoesNotKeepRequestOrServices()
    {
        using var services = new ServiceCollection()
            .AddSpace(o => o.ServiceLifetime = ServiceLifetime.Scoped)
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var space = scope.ServiceProvider.GetRequiredService<ISpace>();
        var request = new KeepContext();

        await space.Send<KeepContext, bool>(request);

        Assert.IsNotNull(request.Used);
        Assert.IsNull(request.Used.Request);
        Assert.IsNull(request.Used.ServiceProvider);
    }

    private static void AssertReleased<TContext>(Func<IServiceProvider, TContext> get, Action<TContext> giveBack)
        where TContext : BaseContext<Req>
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var contexts = Enumerable.Range(0, Contexts).Select(_ => get(services)).ToArray();

        foreach (var context in contexts)
        {
            giveBack(context);
        }

        foreach (var context in contexts)
        {
            Assert.IsNull(context.Request);
            Assert.IsNull(context.ServiceProvider);
            Assert.IsNull(context.Space);
            Assert.AreEqual(CancellationToken.None, context.CancellationToken);
        }
    }
}
