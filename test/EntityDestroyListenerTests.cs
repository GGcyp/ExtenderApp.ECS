using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Entities;
using Xunit;

namespace ECSTest;

/// <summary>
/// 实体销毁监听系统测试：覆盖命中回调、组件快照、批删、按查询删、命令回放删、级联删、
/// 同类型覆盖登记、注销、多类型独立触发，以及回调内销毁其它实体时的嵌套派发正确性。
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

    /// <summary>
    /// 验证按查询销毁仅通知命中实体并保留未匹配实体。
    /// </summary>
    [Fact]
    public void DestroyEntitiesForQuery_InvokesForMatchesOnly()
    {
        using var world = new World();
        var listener = new PositionListener();
        world.RegisterDestroyListener<TestPosition, PositionListener>(listener);

        var first = world.CreateEntity(new TestPosition { X = 1 });
        var second = world.CreateEntity(new TestPosition { X = 2 });
        var survivor = world.CreateEntity(new TestVelocity { Dx = 3 });

        world.DestroyEntitiesForQuery(world.Query<TestPosition>());

        Assert.Equal(2, listener.Received.Count);
        Assert.Contains(listener.Received, position => position.X == 1f);
        Assert.Contains(listener.Received, position => position.X == 2f);
        Assert.False(world.IsAlive(first));
        Assert.False(world.IsAlive(second));
        Assert.True(world.IsAlive(survivor));
        Assert.Equal(1, world.GetEntityCount());
        Assert.Equal(3f, world.GetComponent<TestVelocity>(survivor).Dx);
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
    public void RegisterSecondListenerOfSameType_ReplacesFirst()
    {
        using var world = new World();
        var firstLog = new List<string>();
        var secondLog = new List<string>();
        var first = new TaggedPositionListener("L1", firstLog);
        var second = new TaggedPositionListener("L2", secondLog);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(first);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(second); // 同类型覆盖 L1

        world.DestroyEntity(world.CreateEntity(new TestPosition()));

        Assert.Empty(firstLog);
        Assert.Equal(new[] { "L2:0" }, secondLog);
    }

    /// <summary>
    /// 验证相同组件类型的不同监听器实现仍会覆盖登记。
    /// </summary>
    [Fact]
    public void RegisterDifferentListenerForSameComponent_ReplacesFirst()
    {
        using var world = new World();
        var first = new PositionListener();
        var log = new List<string>();
        var second = new TaggedPositionListener("L2", log);

        world.RegisterDestroyListener<TestPosition, PositionListener>(first);
        world.RegisterDestroyListener<TestPosition, TaggedPositionListener>(second);
        world.DestroyEntity(world.CreateEntity(new TestPosition { X = 3 }));

        Assert.Empty(first.Received);
        Assert.Equal(new[] { "L2:3" }, log);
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
    public void Callback_DestroyOtherEntity_NestedDispatchKeepsValuesCorrect()
    {
        using var world = new World();
        var log = new List<string>();
        var entityA = world.CreateEntity(new TestPosition { X = 1 }, new TestVelocity { Dx = 10 });
        var entityB = world.CreateEntity(new TestPosition { X = 2 }, new TestVelocity { Dx = 20 });

        // D 监听 TestPosition，首次回调时销毁 B；V 监听 TestVelocity 只记录。嵌套事件各读各的行、值必须正确。
        var destroyer = new DestroyOtherListener(world, entityB, log);
        var recorder = new TaggedVelocityListener("V", log);
        world.RegisterDestroyListener<TestPosition, DestroyOtherListener>(destroyer);
        world.RegisterDestroyListener<TestVelocity, TaggedVelocityListener>(recorder);

        world.DestroyEntity(entityA);

        // A 派发：D(Pos:1) → 嵌套销毁 B：D(Pos:2)、V(Vel:20) → 回到 A：V(Vel:10)
        Assert.Equal(new[] { "D:1", "D:2", "V:20", "V:10" }, log);
    }

    /// <summary>
    /// 验证监听器抛出异常后其余监听器及批量销毁仍会完成，并报告首个异常。
    /// </summary>
    [Fact]
    public void Destroy_WhenListenersThrow_CompletesBatchAndReportsFirstError()
    {
        using var world = new World();
        var listener = new ThrowingPositionListener();
        var velocityListener = new VelocityListener();
        world.RegisterDestroyListener<TestPosition, ThrowingPositionListener>(listener);
        world.RegisterDestroyListener<TestVelocity, VelocityListener>(velocityListener);
        var first = world.CreateEntity(new TestPosition { X = 1 }, new TestVelocity { Dx = 10 });
        var second = world.CreateEntity(new TestPosition { X = 2 }, new TestVelocity { Dx = 20 });
        var batch = new[] { first, second };

        var error = Assert.Throws<InvalidOperationException>(() => world.DestroyEntity(batch.AsSpan()));

        Assert.Equal("first", error.Message);
        Assert.Equal(2, listener.Count);
        Assert.Equal(2, velocityListener.Received.Count);
        Assert.Contains(velocityListener.Received, velocity => velocity.Dx == 10f);
        Assert.Contains(velocityListener.Received, velocity => velocity.Dx == 20f);
        Assert.False(world.IsAlive(first));
        Assert.False(world.IsAlive(second));
        Assert.Equal(0, world.GetEntityCount());
    }

    [Fact]
    public void Callback_NestedCascade_LeavesOuterCascadeQueuedUntilParentReturns()
    {
        using var world = new World();
        var log = new List<string>();
        var outer = world.CreateEntity(new TestPosition { X = 1 });
        var outerChild = world.CreateEntity(new TestPosition { X = 2 });
        var inner = world.CreateEntity(new TestPosition { X = 3 });
        var innerChild = world.CreateEntity(new TestPosition { X = 4 });
        world.AddRelation<TestChildOf>(outerChild, outer);
        world.AddRelation<TestChildOf>(innerChild, inner);
        world.RegisterDestroyListener<TestPosition, DestroyOtherListener>(
            new DestroyOtherListener(world, inner, log, cascade: true));

        world.DestroyEntity(outer, cascade: true);

        Assert.Equal(new[] { "D:1", "D:3", "D:4", "D:2" }, log);
        Assert.Equal(0, world.GetEntityCount());
    }

    private sealed class ThrowingPositionListener : IEntityDestroyListener<TestPosition>
    {
        public int Count { get; private set; }

        public void OnEntityDestroyed(TestPosition component)
        {
            Count++;
            throw new InvalidOperationException(component.X == 1 ? "first" : "second");
        }
    }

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

    /// <summary>以「标签:值」格式记录回调的 TestPosition 监听器。</summary>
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

    /// <summary>以「标签:值」格式记录回调的 TestVelocity 监听器（嵌套派发顺序验证用）。</summary>
    private sealed class TaggedVelocityListener : IEntityDestroyListener<TestVelocity>
    {
        private readonly string _tag;
        private readonly List<string> _log;

        public TaggedVelocityListener(string tag, List<string> log)
        {
            _tag = tag;
            _log = log;
        }

        public void OnEntityDestroyed(TestVelocity component) => _log.Add($"{_tag}:{component.Dx}");
    }

    /// <summary>回调内销毁另一个实体的监听器（验证嵌套派发各读各的行）。</summary>
    private sealed class DestroyOtherListener : IEntityDestroyListener<TestPosition>
    {
        private readonly World _world;
        private readonly Entity _target;
        private readonly List<string> _log;
        private bool _triggered;
        private readonly bool _cascade;

        public DestroyOtherListener(World world, Entity target, List<string> log, bool cascade = false)
        {
            _world = world;
            _target = target;
            _cascade = cascade;
            _log = log;
        }

        public void OnEntityDestroyed(TestPosition component)
        {
            _log.Add($"D:{component.X}");
            if (!_triggered)
            {
                _triggered = true;
                _world.DestroyEntity(_target, _cascade);
            }
        }
    }
}
