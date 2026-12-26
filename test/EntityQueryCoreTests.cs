using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using ExtenderApp.ECS.Systems.Parallels;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证原型筛选缓存、行访问和按查询执行的操作遵循相同的查询条件。
/// </summary>
public sealed class EntityQueryCoreTests
{
    #region 版本与销毁

    /// <summary>
    /// 快照当下的段不应再次命中，直接销毁和命令回放均不得删除其中的实体。
    /// </summary>
    [Fact]
    public void Snapshot_ExcludesEqualVersionFromAllConsumers()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entity = world.CreateEntity(new TestPosition());
        var query = world.Query<TestPosition>().SkipUnchanged();
        EntityQuery entities = query;

        Assert.Equal(0, query.Count);
        Assert.Equal(0, entities.Count);
        Assert.False(query.Any());
        Assert.False(entities.Any());
        Assert.False(query.GetEnumerator().MoveNext());
        Assert.False(entities.GetEnumerator().MoveNext());
        query.Query<Action<TestPosition>>(_ => Assert.Fail("委托访问了快照前的段。"));
        entities.Query<Action<Entity>>(_ => Assert.Fail("委托访问了快照前的实体。"));

        world.DestroyEntitiesForQuery(query);
        Assert.True(world.IsAlive(entity));
        world.CommandBuffer.DestroyEntityForQuery(entities);
        world.PlaybackRecordedCommands();
        Assert.True(world.IsAlive(entity));
    }

    /// <summary>
    /// 旧段填满后只统计新增段，命令回放仍使用记录时的版本和筛选条件。
    /// </summary>
    [Fact]
    public void Snapshot_CountAndPlaybackUseVisibleSegmentsOnly()
    {
        using var world = new World(WorldOptions.Lightweight);
        var firstSegment = new Entity[Settings.GetNextArchetypeChunkSize(0)];
        for (int i = 0; i < firstSegment.Length; i++)
            firstSegment[i] = world.CreateEntity(new TestPosition { X = i });
        world.CreateEntity(new TestVelocity());
        var query = world.Query<TestPosition>().SkipUnchanged().Without<Hidden>();
        var entities = world.QueryBuilder().WithAll<TestPosition>().WithNone<Hidden>().Build().SkipUnchanged();
        Assert.Equal(0, query.Count);
        Assert.False(entities.Any());

        world.CommandBuffer.DestroyEntityForQuery(query);
        var a = world.CreateEntity(new TestPosition { X = 20 });
        var b = world.CreateEntity(new TestPosition { X = 21 });
        var hidden = world.CreateEntity(new TestPosition { X = 22 });
        world.AddComponent<Hidden>(hidden);

        Assert.True(query.Any());
        Assert.True(entities.Any());
        Assert.Equal(2, query.Count);
        Assert.Equal(2, entities.Count);
        Assert.Equal(firstSegment.Length + 2, query.SkipUnchanged(false).Count);
        var values = new List<float>();
        query.Query<Action<TestPosition>>(p => values.Add(p.X));
        Assert.Equal(new float[] { 20, 21 }, values);

        world.PlaybackRecordedCommands();
        Assert.False(world.IsAlive(a));
        Assert.False(world.IsAlive(b));
        Assert.True(world.IsAlive(hidden));
        Assert.All(firstSegment, entity => Assert.True(world.IsAlive(entity)));
        Assert.Equal(firstSegment.Length, entities.SkipUnchanged(false).Count);
        Assert.False(query.Any());
    }

    /// <summary>
    /// 新实体进入已有段后，统计、枚举与委托都应返回整段。
    /// </summary>
    [Fact]
    public void Snapshot_ReturnsWholeChangedSegment()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.CreateEntity(new TestPosition());
        var query = world.QueryBuilder().WithAll<TestPosition>().Build().SkipUnchanged();
        world.CreateEntity(new TestPosition());
        int rows = 0;
        foreach (var entity in query)
            rows++;
        Assert.Equal(2, rows);
        Assert.Equal(rows, query.Count);
        int calls = 0;
        query.Query<Action<Entity>>(_ => calls++);
        Assert.Equal(rows, calls);
    }

    #endregion

    #region 筛选与返回列

    /// <summary>
    /// 仅用于筛选的空标签。
    /// </summary>
    private struct Hidden { }

    /// <summary>
    /// 排除标签与构建器的排除条件一致，标签仍然不能用作数据列。
    /// </summary>
    [Fact]
    public void Without_AcceptsTagsAndChecksRequiredComponents()
    {
        using var world = new World(WorldOptions.Lightweight);
        var visible = world.CreateEntity(new TestPosition());
        var hidden = world.CreateEntity(new TestPosition());
        world.AddComponent<Hidden>(hidden);

        var typed = world.Query<TestPosition>();
        EntityQuery entities = typed;
        var filtered = entities.Without<Hidden>();
        Assert.Equal(1, typed.Without<Hidden>().Count);
        Assert.Equal(1, filtered.Count);
        filtered.Query<Action<Entity>>(entity => Assert.Equal(visible, entity));
        Assert.Same(filtered.Core, world.QueryBuilder().WithAll<TestPosition>().WithNone<Hidden>().Build().Core);
        Assert.Throws<ArgumentException>(() => typed.Without<TestPosition>());
        Assert.Throws<ArgumentException>(() => world.QueryBuilder().WithNone<TestPosition>().Build<TestPosition>());
        Assert.Throws<ArgumentOutOfRangeException>(() => world.Query<Hidden>());
    }

    /// <summary>
    /// 等价条件共享原型匹配结果，列顺序、委托和构建器的后续使用互不影响。
    /// </summary>
    [Fact]
    public void EquivalentFilters_ShareCoreAndKeepSeparateProjections()
    {
        using var world = new World(WorldOptions.Lightweight);
        var both = world.CreateEntity(new TestPosition { X = 3 }, new TestVelocity { Dx = 7 });
        world.CreateEntity(new TestVelocity());

        var builder = world.QueryBuilder().WithAll<TestVelocity>();
        var positions = builder.Build<TestPosition>();
        var pair = world.Query<TestPosition, TestVelocity>();
        var reversed = world.QueryBuilder().Build<TestVelocity, TestPosition>();
        EntityQuery entities = pair;

        Assert.Equal(2, builder.Build().Count);
        Assert.Same(entities.Core, ((EntityQuery)positions).Core);
        Assert.Same(entities.Core, ((EntityQuery)reversed).Core);
        Assert.Same(entities.Core, world.QueryBuilder().WithAll<TestPosition, TestVelocity>().Build().Core);
        Assert.NotSame(entities.Core, builder.Build().Core);
        Assert.Equal(1, entities.Count);

        var found = new List<Entity>();
        entities.Query<Action<Entity>>(found.Add);
        Assert.Equal(new[] { both }, found);
        pair.Query<Action<TestVelocity, RefRW<TestPosition>>>((velocity, position) => position.Value.X += velocity.Dx);
        Assert.Equal(10f, world.GetComponent<TestPosition>(both).X);
        positions.Query<Action<TestPosition>>(position => Assert.Equal(10f, position.X));
        Assert.Throws<NotSupportedException>(() => positions.Query<Action<TestVelocity>>(_ => { }));
        Assert.Throws<NotSupportedException>(() => entities.Query<Action<TestPosition>>(_ => { }));
    }

    /// <summary>
    /// 验证组件与关系联合筛选，并复用已缓存的查询跟踪关系增加及移除。
    /// </summary>
    [Fact]
    public void CombinedComponentAndRelationFilters_RefreshCachedQuery()
    {
        using var world = new World(WorldOptions.Lightweight);
        var target = world.CreateEntity();
        var otherTarget = world.CreateEntity();
        var velocity = world.CreateEntity(new TestPosition { X = 1 }, new TestVelocity());
        var health = world.CreateEntity(new TestPosition { X = 2 }, new TestHealth());
        var both = world.CreateEntity(new TestPosition { X = 3 }, new TestVelocity(), new TestHealth());
        var noAny = world.CreateEntity(new TestPosition { X = 4 });
        var noAll = world.CreateEntity(new TestVelocity());
        var excluded = world.CreateEntity(new TestPosition { X = 5 }, new TestVelocity(), new TestTag());
        var wrongRelation = world.CreateEntity(new TestPosition { X = 6 }, new TestHealth());

        world.AddRelation<TestChildOf>(velocity, target);
        world.AddRelation<TestChildOf>(health, otherTarget);
        world.AddRelation<TestChildOf>(noAny, target);
        world.AddRelation<TestChildOf>(noAll, target);
        world.AddRelation<TestChildOf>(excluded, target);
        world.AddRelation<TestOwnedBy>(wrongRelation, target);

        var query = world.QueryBuilder()
            .WithAll<TestPosition>()
            .WithAny<TestVelocity, TestHealth>()
            .WithNone<TestTag>()
            .WithRelation<TestChildOf>()
            .Build<TestPosition>();
        EntityQuery entities = query;

        var found = new List<Entity>();
        foreach (var row in query)
        {
            row.Deconstruct(out RefRW<TestPosition> position, out Entity entity);
            Assert.Equal(entity == velocity ? 1f : 2f, position.Value.X);
            found.Add(entity);
        }
        Assert.Equal(2, query.Count);
        Assert.Equal(2, found.Count);
        Assert.Contains(velocity, found);
        Assert.Contains(health, found);

        world.RemoveRelation<TestChildOf>(velocity);
        world.AddRelation<TestChildOf>(both, otherTarget);
        found.Clear();
        entities.Query<Action<Entity>>(found.Add);

        Assert.Equal(2, entities.Count);
        Assert.Equal(2, found.Count);
        Assert.Contains(health, found);
        Assert.Contains(both, found);
    }

    #endregion

    #region 生命周期与世界归属

    /// <summary>
    /// 已共享的查询核心在原型移除后重新匹配，并能继续接收新原型。
    /// </summary>
    [Fact]
    public void SharedCore_RefreshesAfterArchetypeRemovalAndRecreation()
    {
        using var world = new World(WorldOptions.Lightweight);
        var query = world.Query<TestPosition>();
        var entities = world.QueryBuilder().WithAll<TestPosition>().Build();
        Assert.Same(entities.Core, ((EntityQuery)query).Core);
        var first = world.CreateEntity(new TestPosition());
        world.CreateEntity(new TestPosition(), new TestVelocity());
        Assert.Equal(2, query.Count);

        world.DestroyEntity(first);
        var mask = new ComponentMask(ComponentType.Create<TestPosition>());
        Assert.True(world.AManager.RemoveArchetype(mask, default, dispose: true));
        Assert.Equal(1, entities.Core.ArchetypeCount);
        Assert.Equal(1, query.Count);
        world.CreateEntity(new TestPosition());
        Assert.Equal(2, entities.Count);
        Assert.Equal(2, entities.Core.ArchetypeCount);
        int rows = 0;
        foreach (var row in query)
            rows++;
        Assert.Equal(entities.Count, rows);
    }

    /// <summary>
    /// 区分默认值、有效但没有命中的查询，以及已经释放的世界。
    /// </summary>
    [Fact]
    public void QueryState_DistinguishesDefaultEmptyAndDisposed()
    {
        EntityQuery uninitialized = default;
        Assert.True(uninitialized.IsEmpty);
        Assert.False(uninitialized.IsValid);
        Assert.Throws<InvalidOperationException>(() => uninitialized.Any());

        using var world = new World(WorldOptions.Lightweight);
        var builder = world.QueryBuilder();
        var query = builder.Build<TestPosition>();
        EntityQuery entities = query;
        Assert.True(query.IsValid);
        Assert.False(query.IsEmpty);
        Assert.False(query.Any());
        world.CreateEntity(new TestPosition());
        Assert.Equal(1, entities.Count);

        world.Dispose();
        Assert.False(query.IsValid);
        Assert.False(entities.IsValid);
        Assert.Throws<ObjectDisposedException>(() => query.Count);
        Assert.Throws<ObjectDisposedException>(() => entities.Any());
        Assert.Throws<ObjectDisposedException>(() => query.GetEnumerator());
        Assert.Throws<ObjectDisposedException>(() => entities.Query<Action<Entity>>(_ => { }));
        Assert.Throws<ObjectDisposedException>(() => query.SkipUnchanged());
        Assert.Throws<ObjectDisposedException>(() => entities.SkipUnchanged(false));
        Assert.Throws<ObjectDisposedException>(() => query.Without<Hidden>());
        Assert.Throws<ObjectDisposedException>(() => builder.Build());
    }

    /// <summary>
    /// 将命中实体的销毁操作写入作业所在世界的命令缓冲区。
    /// </summary>
    private struct DestroyJob : IParallelSystem
    {
        /// <summary>
        /// 记录当前切片内的实体销毁命令。
        /// </summary>
        /// <param name="queryResult">分配给该作业的查询切片。</param>
        /// <param name="updateContext">提交作业的世界上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            foreach (var entity in queryResult)
                updateContext.CommandBuffer.DestroyEntity(entity);
        }
    }

    /// <summary>
    /// 即使两世界的实体句柄相同，提交作业前也必须拒绝外部世界的查询。
    /// </summary>
    [Fact]
    public void ParallelSubmission_RejectsForeignWorldBeforeScheduling()
    {
        using var source = new World(WorldOptions.Lightweight);
        using var target = new World();
        var first = source.CreateEntity(new TestPosition());
        var second = target.CreateEntity(new TestVelocity());
        Assert.Equal(first, second);
        var foreign = source.QueryBuilder().WithAll<TestPosition>();
        var context = new SystemUpdateContext(target.WCManager, target.EQManager, target.CommandBuffer,
            target.PJManager, target.EManager, target, 0, 0, 0);

        target.PJManager.BeginGroup();
        try
        {
            Assert.Throws<ArgumentException>(() => context.AddParallelSystem<DestroyJob>(foreign));
            Assert.Throws<ArgumentException>(() => context.AddParallelSystem(new DestroyJob(), foreign));
            Assert.Throws<ArgumentException>(() => context.AddParallelSystem<DestroyJob>(source.QueryBuilder().WithAll<TestHealth>()));
            Assert.Throws<InvalidOperationException>(() => context.GetDependency<DestroyJob>());
        }
        finally
        {
            target.PJManager.EndGroup();
        }
        target.PlaybackRecordedCommands();
        Assert.True(source.IsAlive(first));
        Assert.True(target.IsAlive(second));
    }

    #endregion
}
