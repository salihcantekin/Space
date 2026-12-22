using Microsoft.Extensions.DependencyInjection;
using Space.Abstraction;
using Space.Abstraction.Attributes;
using Space.Abstraction.Context;
using Space.DependencyInjection;

namespace Space.Tests.Notification;

[TestClass]
public class RuntimeTypePublishTests
{
    public interface IDomainEvent { Log Log { get; } }
    public record Paid(Log Log) : IDomainEvent;
    public record PaidLate(Log Log) : Paid(Log);
    public readonly record struct Refunded(Log Log) : IDomainEvent;
    public record Unheard(Log Log) : IDomainEvent;
    public record Gated(Log Log, TaskCompletionSource Gate) : IGatedEvent;
    public record Failing(Log Log, TaskCompletionSource Gate) : IFailingEvent;
    public interface IFailingEvent { Log Log { get; } TaskCompletionSource Gate { get; } }
    public interface IGatedEvent { Log Log { get; } TaskCompletionSource Gate { get; } }

    public sealed class Log
    {
        private readonly List<string> entries = [];
        public void Add(string entry) { lock (entries) entries.Add(entry); }
        public string[] Entries { get { lock (entries) return [.. entries]; } }
    }

    public class RuntimeTypeListeners
    {
        [Notification]
        public ValueTask OnPaid(NotificationContext<Paid> ctx) => Write(ctx.Request.Log, "Paid", ctx.Space);

        [Notification]
        public ValueTask OnRefunded(NotificationContext<Refunded> ctx) => Write(ctx.Request.Log, "Refunded", ctx.Space);

        [Notification]
        public ValueTask OnAny(NotificationContext<IDomainEvent> ctx) => Write(ctx.Request.Log, "IDomainEvent", ctx.Space);

        [Notification]
        public async ValueTask OnGated(NotificationContext<Gated> ctx)
        {
            ctx.Request.Log.Add("Gated started");
            await ctx.Request.Gate.Task;
            ctx.Request.Log.Add("Gated done");
        }

        [Notification]
        public ValueTask OnAnyGated(NotificationContext<IGatedEvent> ctx) => Write(ctx.Request.Log, "IGatedEvent", ctx.Space);

        // Not async: throws before returning a task
        [Notification]
        public ValueTask OnFailing(NotificationContext<Failing> ctx) => throw new InvalidOperationException("listener failed");

        [Notification]
        public async ValueTask OnAnyFailing(NotificationContext<IFailingEvent> ctx)
        {
            await ctx.Request.Gate.Task;
            ctx.Request.Log.Add("IFailingEvent");
        }

        private static ValueTask Write(Log log, string entry, ISpace space)
        {
            Assert.IsNotNull(space);
            log.Add(entry);
            return default;
        }
    }

    private static ServiceProvider Build(ServiceLifetime lifetime, NotificationDispatchType dispatchType = NotificationDispatchType.Sequential)
    {
        var services = new ServiceCollection();
        services.AddSpace(opt =>
        {
            opt.ServiceLifetime = lifetime;
            opt.NotificationDispatchType = dispatchType;
        });
        return services.BuildServiceProvider();
    }

    [TestMethod]
    [DataRow(ServiceLifetime.Singleton)]
    [DataRow(ServiceLifetime.Scoped)]
    [DataRow(ServiceLifetime.Transient)]
    public async Task PublishedAsInterface_ReachesRuntimeAndDeclaredTypeListeners(ServiceLifetime lifetime)
    {
        using var provider = Build(lifetime);
        var space = provider.GetRequiredService<ISpace>();
        var log = new Log();
        IDomainEvent paid = new Paid(log);

        await space.Publish(paid);
        CollectionAssert.AreEqual(new[] { "Paid", "IDomainEvent" }, log.Entries);

        await space.Publish(paid, NotificationDispatchType.Parallel);
        CollectionAssert.AreEquivalent(new[] { "Paid", "IDomainEvent", "Paid", "IDomainEvent" }, log.Entries);
    }

    [TestMethod]
    public async Task PublishedAsObject_ReachesRuntimeTypeListeners()
    {
        using var provider = Build(ServiceLifetime.Scoped);
        var space = provider.GetRequiredService<ISpace>();
        var log = new Log();

        await space.Publish<object>(new Paid(log));
        await space.Publish<object>(new Refunded(log));

        CollectionAssert.AreEqual(new[] { "Paid", "Refunded" }, log.Entries);
    }

    [TestMethod]
    public async Task PublishedAsOwnType_RunsOwnListenersOnce()
    {
        using var provider = Build(ServiceLifetime.Scoped);
        var log = new Log();

        await provider.GetRequiredService<ISpace>().Publish(new Paid(log));

        CollectionAssert.AreEqual(new[] { "Paid" }, log.Entries);
    }

    [TestMethod]
    public async Task DeclaredTypeListenersStillRun_WhenRuntimeTypeHasNone()
    {
        using var provider = Build(ServiceLifetime.Scoped);
        var space = provider.GetRequiredService<ISpace>();
        var log = new Log();

        await space.Publish<IDomainEvent>(new Unheard(log));
        await space.Publish<Paid>(new PaidLate(log));

        CollectionAssert.AreEqual(new[] { "IDomainEvent", "Paid" }, log.Entries);
    }

    [TestMethod]
    public async Task NoListenerOrNullEvent_DoesNothing()
    {
        using var provider = Build(ServiceLifetime.Scoped);
        var space = provider.GetRequiredService<ISpace>();
        var log = new Log();

        await space.Publish<object>(new Unheard(log));
        await space.Publish<object>(null);

        Assert.IsEmpty(log.Entries);
    }

    [TestMethod]
    [DataRow(NotificationDispatchType.Sequential)]
    [DataRow(NotificationDispatchType.Parallel)]
    public async Task FailingRuntimeListener_StopsDeclaredListenersOnlyWhenSequential(NotificationDispatchType dispatchType)
    {
        using var provider = Build(ServiceLifetime.Scoped);
        var log = new Log();
        IFailingEvent evt = new Failing(log, new TaskCompletionSource());

        var publish = provider.GetRequiredService<ISpace>().Publish(evt, dispatchType).AsTask();
        var isParallel = dispatchType == NotificationDispatchType.Parallel;
        Assert.AreEqual(!isParallel, publish.IsCompleted);

        evt.Gate.SetResult();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => publish);

        string[] expected = isParallel ? ["IFailingEvent"] : [];
        CollectionAssert.AreEqual(expected, log.Entries);
    }

    [TestMethod]
    [DataRow(NotificationDispatchType.Sequential, false)]
    [DataRow(NotificationDispatchType.Sequential, true)]
    [DataRow(NotificationDispatchType.Parallel, false)]
    [DataRow(NotificationDispatchType.Parallel, true)]
    public async Task DispatchType_AppliesAcrossRuntimeAndDeclaredListeners(NotificationDispatchType dispatchType, bool perCall)
    {
        var configured = perCall ? 1 - dispatchType : dispatchType;
        using var provider = Build(ServiceLifetime.Scoped, configured);
        var space = provider.GetRequiredService<ISpace>();
        var log = new Log();
        IGatedEvent evt = new Gated(log, new TaskCompletionSource());

        var publish = perCall ? space.Publish(evt, dispatchType) : space.Publish(evt);

        string[] beforeRelease = dispatchType == NotificationDispatchType.Parallel
            ? ["Gated started", "IGatedEvent"]
            : ["Gated started"];
        CollectionAssert.AreEqual(beforeRelease, log.Entries);

        evt.Gate.SetResult();
        await publish;

        CollectionAssert.AreEquivalent(new[] { "Gated started", "Gated done", "IGatedEvent" }, log.Entries);
    }
}
