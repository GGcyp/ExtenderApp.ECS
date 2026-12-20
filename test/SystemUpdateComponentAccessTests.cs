using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>验证更新上下文能直接访问单个组件，不依赖 Lookup。</summary>
public sealed class SystemUpdateComponentAccessTests
{
    private readonly record struct Counter(int Value);
    private readonly record struct Missing(int Value);
    private struct Tag { }
    private readonly record struct Targets(Entity Present, Entity Empty, Entity Stale);

    private struct CheckAccessSystem : ISystem
    {
        /// <summary>验证直接读写、空标签与失效实体。</summary>
        public void OnUpdate(ref SystemUpdateContext context)
        {
            var targets = context.GetWorldComponent<Targets>();
            Assert.True(context.HasComponent<Counter>(targets.Present));
            Assert.True(context.HasComponent<Tag>(targets.Present));
            Assert.True(context.TryGetComponent<Counter>(targets.Present, out var value));
            Assert.Equal(new Counter(7), value);
            Assert.True(context.TrySetComponent(targets.Present, new Counter(11)));
            Assert.Equal(new Counter(11), context.GetComponent<Counter>(targets.Present));
            var operation = context.GetEntityComponentOperation(targets.Present);
            Assert.True(operation.HasComponent<Counter>());
            Assert.True(operation.TryGetComponent<Counter>(out var sameValue));
            Assert.Equal(new Counter(11), sameValue);
            Assert.True(operation.TrySetComponent(new Counter(12)));
            Assert.Equal(new Counter(12), context.GetComponent<Counter>(targets.Present));

            Assert.False(context.HasComponent<Missing>(targets.Present));
            Assert.False(context.TryGetComponent<Missing>(targets.Present, out _));
            Assert.False(context.TrySetComponent(targets.Present, new Missing(1)));
            Assert.False(context.HasComponent<Counter>(targets.Empty));
            Assert.False(context.TryGetComponent<Counter>(targets.Stale, out _));
            Assert.False(context.TrySetComponent(targets.Stale, new Counter(99)));

            Assert.True(context.TryGetLookup(targets.Present, out var lookup));
            Assert.Equal(new Counter(12), lookup.GetComponent<Counter>());
        }

        /// <summary>无需初始化。</summary>
        public void OnCreate(ref SystemCreateContext context) { }
        /// <summary>无需启动操作。</summary>
        public void OnStart() { }
        /// <summary>无需停止操作。</summary>
        public void OnStop() { }
        /// <summary>无需释放资源。</summary>
        public void OnDestroy() { }
    }

    /// <summary>在普通系统刷新中验证，不开启直接结构修改。</summary>
    [Fact]
    public void DirectSingleComponentAccess_DoesNotRequireLookupOrStructuralChanges()
    {
        using var world = new World();
        var stale = world.CreateEntity(new Counter(2));
        world.DestroyEntity(stale);
        var present = world.CreateEntity(new Counter(7));
        world.AddComponent<Tag>(present);
        var empty = world.CreateEntity();
        world.SetWorldComponent(new Targets(present, empty, stale));
        world.AddDefaultFrameSystem<CheckAccessSystem>();
        world.InitializeSystems();
        world.StartSystems();
        world.Update(.016f);

        Assert.Equal(new Counter(12), world.GetComponent<Counter>(present));
    }

    /// <summary>操作结构体在其他线程不能读取或写入。</summary>
    [Fact]
    public void EntityComponentOperation_RejectsOtherThread()
    {
        using var world = new World();
        var entity = world.CreateEntity(new Counter(7));
        var operation = world.GetEntityComponentOperation(entity);
        Exception? read = null;
        Exception? write = null;
        var thread = new Thread(() =>
        {
            try { operation.TryGetComponent<Counter>(out _); }
            catch (Exception error) { read = error; }
            try { operation.TrySetComponent(new Counter(99)); }
            catch (Exception error) { write = error; }
        });
        thread.Start();
        thread.Join();

        Assert.IsType<InvalidOperationException>(read);
        Assert.IsType<InvalidOperationException>(write);
        Assert.Equal(new Counter(7), world.GetComponent<Counter>(entity));
    }
}
