using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Entities;
using Xunit;

namespace ECSTest;

/// <summary>
/// 修复批次回归测试：命令缓冲 ModifyComponent、关系保留、SkipUnchanged 快照语义、
/// 陈旧 lookup 失效、销毁监听重入、主线程归属与存活枚举。
/// </summary>
public sealed class FixRegressionTests
{
    [Fact]
    public void CommandBuffer_ModifyComponent_PlaybackAppliesMask()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 1, Y = 2 });

        var mask = new ComponentMask();
        mask.Add<TestPosition>();
        mask.Add<TestVelocity>();
        world.CommandBuffer.ModifyComponent(e, mask);
        world.PlaybackRecordedCommands();

        Assert.Equal(1, world.Query<TestPosition, TestVelocity>().Count);
        Assert.Equal(1f, world.GetComponent<TestPosition>(e).X);
        Assert.Equal(0f, world.GetComponent<TestVelocity>(e).Dx);

        // 再次 Modify 为仅含 Velocity 的掩码：Position 应被移除
        var mask2 = new ComponentMask();
        mask2.Add<TestVelocity>();
        world.CommandBuffer.ModifyComponent(e, mask2);
        world.PlaybackRecordedCommands();

        Assert.Equal(0, world.Query<TestPosition>().Count);
        Assert.Equal(1, world.Query<TestVelocity>().Count);
    }

    /// <summary>
    /// 验证命令缓冲移除全部普通组件后仍保留正向和反向关系。
    /// </summary>
    [Fact]
    public void CommandBuffer_ComponentCommands_PreserveRelations()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        world.AddRelation<TestChildOf>(child, parent);

        // SetComponent 引发迁移：关系不得丢失
        world.CommandBuffer.SetComponent(child, new TestVelocity { Dx = 3, Dy = 4 });
        world.PlaybackRecordedCommands();
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);

        // AddComponent（无数据）
        world.CommandBuffer.AddComponent<TestTag>(child);
        world.PlaybackRecordedCommands();
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out target));
        Assert.Equal(parent, target);

        // RemoveComponent：只删组件，关系保留
        world.CommandBuffer.RemoveComponent<TestPosition>(child);
        world.PlaybackRecordedCommands();
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out target));
        Assert.Equal(parent, target);
        Assert.Equal(0, world.Query<TestPosition>().Count);

        // RemoveComponent 至组件清空：迁移到纯关系 Archetype，关系仍保留
        world.CommandBuffer.RemoveComponent<TestVelocity>(child);
        world.CommandBuffer.RemoveComponent<TestTag>(child);
        world.PlaybackRecordedCommands();
        Assert.True(world.EManager.TryGetArchetype(child, out var archetype, out _));
        Assert.NotNull(archetype);
        Assert.True(archetype.ComponentMask.IsEmpty);
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out target));
        Assert.Equal(parent, target);

        var incoming = world.GetIncomingRelations(parent);
        Assert.True(incoming.MoveNext());
        Assert.Equal(child, incoming.Current.Source);
        Assert.True(incoming.Current.Relations.On<TestChildOf>());
        Assert.False(incoming.MoveNext());
    }

    /// <summary>
    /// 验证版本快照后只枚举发生变化的块中的新实体及其数据。
    /// </summary>
    [Fact]
    public void SkipUnchanged_IteratesOnlyRowsTouchedAfterSnapshot()
    {
        using var world = new World();

        // 先填满 Position 原型的首个段（容量 16）
        for (int i = 1; i <= 16; i++)
            world.CreateEntity(new TestPosition { X = i, Y = 0 });

        // 制造一次与 Position 无关的结构变更，使快照版本高于旧段的盖戳版本
        world.CreateEntity(new TestVelocity { Dx = 0, Dy = 0 });

        var query = world.Query<TestPosition>().SkipUnchanged();

        // 快照之后新增的实体落在新段（新块），应被遍历到；旧段未再触碰，应被跳过
        var first = world.CreateEntity(new TestPosition { X = 30, Y = 0 });
        var second = world.CreateEntity(new TestPosition { X = 40, Y = 0 });

        var found = new List<(Entity Entity, float X)>();
        foreach (var row in query)
        {
            row.Deconstruct(out RefRW<TestPosition> pos, out Entity entity);
            found.Add((entity, pos.Value.X));
        }

        Assert.Equal(2, found.Count);
        Assert.Contains((first, 30f), found);
        Assert.Contains((second, 40f), found);
    }

    [Fact]
    public void EntityComponentLookup_AfterDestroy_Invalidates()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        var lookup = world.GetEntityComponentLookup(e);

        Assert.True(lookup.TryGetComponent(out TestPosition p));
        Assert.Equal(1f, p.X);

        world.DestroyEntity(e);
        Assert.False(lookup.TryGetComponent<TestPosition>(out _));
        Assert.Throws<InvalidOperationException>(() => lookup.GetComponent<TestPosition>());
    }

    [Fact]
    public void DestroyListener_NestedDestroyOfOtherEntity_KeepsWorldConsistent()
    {
        using var world = new World();
        var a = world.CreateEntity(new TestPosition { X = 1, Y = 1 });
        var b = world.CreateEntity(new TestPosition { X = 2, Y = 2 });
        var c = world.CreateEntity(new TestPosition { X = 3, Y = 3 });

        // 回调内销毁另一个实体（受害者同样含 TestPosition，监听器用一次性标志避免对同一实体递归回调）
        var listener = new PositionDestroyingListener(world, c);
        world.RegisterDestroyListener<TestPosition, PositionDestroyingListener>(listener);

        world.DestroyEntity(a);

        Assert.False(world.EManager.IsAlive(a));
        Assert.False(world.EManager.IsAlive(c));
        Assert.True(world.EManager.IsAlive(b));
        Assert.Equal(1, world.Query<TestPosition>().Count);
        Assert.Equal(2f, world.GetComponent<TestPosition>(b).X);
    }

    private sealed class PositionDestroyingListener : IEntityDestroyListener<TestPosition>
    {
        private readonly World _world;
        private readonly Entity _victim;
        private int _fired;

        public PositionDestroyingListener(World world, Entity victim)
        {
            _world = world;
            _victim = victim;
        }

        public void OnEntityDestroyed(TestPosition component)
        {
            if (Interlocked.Exchange(ref _fired, 1) == 0)
                _world.DestroyEntity(_victim);
        }
    }

    [Fact]
    public void EntityManager_AliveEnumerator_IncludesFirstGenerationEntities()
    {
        using var world = new World();
        var a = world.CreateEntity();
        var b = world.CreateEntity();
        var c = world.CreateEntity();
        world.DestroyEntity(b);

        var alive = new List<int>();
        foreach (var info in world.EManager)
            alive.Add(info.Id);

        Assert.Equal(2, alive.Count);
        Assert.Contains(a.Id, alive);
        Assert.Contains(c.Id, alive);
        Assert.DoesNotContain(b.Id, alive);
    }

    [Fact]
    public void WorldApis_FromForeignThread_Throw()
    {
        using var world = new World();

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                world.CreateEntity(new TestPosition());
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.Start();
        thread.Join();

        Assert.NotNull(captured);
        Assert.IsType<InvalidOperationException>(captured);
    }

    [Fact]
    public void GetChildren_AfterOverwriteTarget_MovesChildAcrossLists()
    {
        using var world = new World();
        var child = world.CreateEntity();
        var parent1 = world.CreateEntity();
        var parent2 = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent1);
        Assert.Equal(1, CountChildren(parent1));

        world.AddRelation<TestChildOf>(child, parent2);

        Assert.Equal(0, CountChildren(parent1));
        Assert.Equal(1, CountChildren(parent2));

        var found = new List<Entity>();
        foreach (var entity in world.GetChildren(parent2))
            found.Add(entity);
        Assert.Equal(child, found[0]);

        int CountChildren(Entity parent)
        {
            int count = 0;
            foreach (var _ in world.GetChildren(parent))
                count++;
            return count;
        }
    }
}
