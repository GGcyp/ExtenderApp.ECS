using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Entities;
using Xunit;

namespace ECSTest;

/// <summary>
/// 实体销毁监听系统测试：覆盖命中回调、组件快照、批删、按查询删、命令回放删、级联删、
/// 幂等与注销、多类型独立触发，以及回调重入（销毁自身/销毁其它实体）时的快照隔离。
/// </summary>
public sealed class EntityDestroyListenerTests
{
    [Fact]
    public void Destroy_WithWatchedComponent_InvokesListenerWithSnapshot()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var e = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        world.DestroyEntity(e);

        var received = Assert.Single(listener.Received);
        Assert.Equal(1f, received.X);
        Assert.Equal(2f, received.Y);
    }

    [Fact]
    public void Destroy_EntityWithoutWatchedComponent_DoesNotInvoke()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var e = world.CreateEntity(new TestVelocity { Dx = 1 });
        world.DestroyEntity(e);

        Assert.Empty(listener.Received);
    }

    [Fact]
    public void Destroy_EntityWithoutComponents_DoesNotInvoke()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var e = world.CreateEntity();
        world.DestroyEntity(e);

        Assert.Empty(listener.Received);
    }

    [Fact]
    public void BatchDestroy_InvokesOncePerEntity()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var entities = new Entity[4];
        for (int i = 0; i < entities.Length; i++)
            entities[i] = world.CreateEntity(new TestPosition { X = i });

        world.DestroyEntity(entities.AsSpan());

        Assert.Equal(4, listener.Received.Count);
        for (int i = 0; i < 4; i++)
            Assert.Equal(i, listener.Received[i].X);
    }

    [Fact]
    public void DestroyEntitiesForQuery_InvokesForMatchesOnly()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        world.CreateEntity(new TestPosition { X = 1 });
        world.CreateEntity(new TestPosition { X = 2 });
        world.CreateEntity(new TestVelocity());

        world.DestroyEntitiesForQuery(world.Query<TestPosition>());

        Assert.Equal(2, listener.Received.Count);
    }

    [Fact]
    public void CommandBufferDestroy_PlaybackInvokesListener()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var e = world.CreateEntity(new TestPosition { X = 5 });
        world.CommandBuffer.DestroyEntity(e);
        Assert.Empty(listener.Received);

        world.PlaybackRecordedCommands();

        var received = Assert.Single(listener.Received);
        Assert.Equal(5f, received.X);
    }

    [Fact]
    public void DestroyTwice_InvokesOnlyOnce()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);
        world.DestroyEntity(e); // 版本已递增，二次销毁不触发

        Assert.Single(listener.Received);
    }

    [Fact]
    public void RegisterSameListenerTwice_IsIdempotent()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        Assert.Single(listener.Received);
    }

    [Fact]
    public void Unregister_StopsFutureCallbacks()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        world.DestroyEntity(world.CreateEntity(new TestPosition()));
        Assert.Single(listener.Received);

        world.UnregisterDestroyListener<TestPosition, PositionListener>(listener);
        world.DestroyEntity(world.CreateEntity(new TestPosition()));

        Assert.Single(listener.Received); // 注销后不再增长
    }

    [Fact]
    public void MultipleListenersSameType_InvokeInRegistrationOrder()
    {
        using var world = new World();
        var log = new List<string>();
        var first = new TaggedPositionListener("L1", log);
        var second = new TaggedPositionListener("L2", log);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(first);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(second);

        world.DestroyEntity(world.CreateEntity(new TestPosition()));

        Assert.Equal(new[] { "L1:0", "L2:0" }, log);
    }

    [Fact]
    public void MultipleTypes_EachInvokedIndependentlyWithOwnComponent()
    {
        using var world = new World();
        var positionListener = new PositionListener();
        var velocityListener = new VelocityListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(positionListener);
        world.RegisterDestroyListener<TestVelocity, VelocityListener>(velocityListener);

        world.DestroyEntity(world.CreateEntity(
            new TestPosition { X = 1 },
            new TestVelocity { Dx = 2 }));

        var position = Assert.Single(positionListener.Received);
        var velocity = Assert.Single(velocityListener.Received);
        Assert.Equal(1f, position.X);
        Assert.Equal(2f, velocity.Dx);
    }

    [Fact]
    public void ClassComponent_ListenerReceivesSameReference()
    {
        using var world = new World();
        var listener = new ContextListener();
        world.RegisterDestroyListener<TestEcsContext, ContextListener>(listener);

        var context = new TestEcsContext { Name = "ctx", Id = 7 };
        world.DestroyEntity(world.CreateEntity(context));

        Assert.Same(context, Assert.Single(listener.Received));
    }

    [Fact]
    public void CascadeDestroy_InvokesParentThenChild()
    {
        using var world = new World();
        var log = new List<string>();
        var listener = new TaggedPositionListener("P", log);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(listener);

        var parent = world.CreateEntity(new TestPosition { X = 1 });
        var child = world.CreateEntity(new TestPosition { X = 2 });
        world.AddRelation<TestChildOf>(child, parent);

        world.DestroyEntity(parent, cascade: true);

        Assert.Equal(new[] { "P:1", "P:2" }, log);
    }

    [Fact]
    public void ReentrantCallback_DestroySameEntity_DoesNotRecurse()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 1 });
        var listener = new SelfDestroyListener(world, e);
        world.RegisterDestroyListener<TestPosition, SelfDestroyListener>(listener);

        world.DestroyEntity(e);

        Assert.Equal(1, listener.CallCount);
        Assert.False(world.EManager.IsAlive(e));
    }

    [Fact]
    public void ReentrantCallback_DestroyOtherEntity_NestedSnapshotsStayIsolated()
    {
        using var world = new World();
        var log = new List<string>();
        var entityA = world.CreateEntity(new TestPosition { X = 1 });
        var entityB = world.CreateEntity(new TestPosition { X = 2 });

        // D 监听器首次回调时销毁 B；L2 监听器只记录。两者同类型、同事件嵌套，快照必须各自正确。
        var destroyer = new DestroyOtherListener(world, entityB, log);
        var recorder = new TaggedPositionListener("L2", log);
        world.RegisterDestroyListener<TestPosition, DestroyOtherListener>(destroyer);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(recorder);

        world.DestroyEntity(entityA);

        // A 派发：D(1) → 嵌套销毁 B：D(2)、L2(2) → 回到 A：L2(1)
        Assert.Equal(new[] { "D:1", "D:2", "L2:2", "L2:1" }, log);
    }

    /// <summary>记录收到的 TestPosition 组件值的监听器。</summary>
    private sealed class PositionListener : IEntityDestroyListener<TestPosition>
    {
        public readonly List<TestPosition> Received = new();
        public void OnEntityDestroyed(TestPosition component) => Received.Add(component);
    }

    /// <summary>记录收到的 TestVelocity 组件值的监听器。</summary>
    private sealed class VelocityListener : IEntityDestroyListener<TestVelocity>
    {
        public readonly List<TestVelocity> Received = new();
        public void OnEntityDestroyed(TestVelocity component) => Received.Add(component);
    }

    /// <summary>记录收到的 TestEcsContext 组件引用的监听器。</summary>
    private sealed class ContextListener : IEntityDestroyListener<TestEcsContext>
    {
        public readonly List<TestEcsContext> Received = new();
        public void OnEntityDestroyed(TestEcsContext component) => Received.Add(component);
    }

    /// <summary>以「标签:值」格式记录回调的 TestPosition 监听器（验证回调顺序）。</summary>
    private sealed class TaggedPositionListener : IEntityDestroyListener<TestPosition>
    {
        private readonly string _tag;
        private readonly List<string> _log;

        public TaggedPositionListener(string tag, List<string> log)
        {
            _tag = tag;
            _log = log;
        }

        public void OnEntityDestroyed(TestPosition component) => _log.Add($"{_tag}:{component.X}");
    }

    /// <summary>回调内再次销毁自身实体的监听器（验证版本校验拦截，不递归）。</summary>
    private sealed class SelfDestroyListener : IEntityDestroyListener<TestPosition>
    {
        private readonly World _world;
        private readonly Entity _self;

        public int CallCount;

        public SelfDestroyListener(World world, Entity self)
        {
            _world = world;
            _self = self;
        }

        public void OnEntityDestroyed(TestPosition component)
        {
            CallCount++;
            _world.DestroyEntity(_self);
        }
    }

    /// <summary>回调内销毁另一个实体的监听器（验证嵌套事件快照隔离）。</summary>
    private sealed class DestroyOtherListener : IEntityDestroyListener<TestPosition>
    {
        private readonly World _world;
        private readonly Entity _target;
        private readonly List<string> _log;
        private bool _triggered;

        public DestroyOtherListener(World world, Entity target, List<string> log)
        {
            _world = world;
            _target = target;
            _log = log;
        }

        public void OnEntityDestroyed(TestPosition component)
        {
            _log.Add($"D:{component.X}");
            if (!_triggered)
            {
                _triggered = true;
                _world.DestroyEntity(_target);
            }
        }
    }
}
