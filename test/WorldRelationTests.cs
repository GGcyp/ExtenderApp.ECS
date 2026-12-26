using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Entities;
using Xunit;

namespace ECSTest;

/// <summary>
/// 覆盖 <see cref="World" /> 关系 API 的行为：目标行内存储、原地改写、迁移保留、按目标查询与悬挂目标语义。
/// </summary>
public sealed class WorldRelationTests
{
    /// <summary>
    /// 验证逐次移除两种关系时，迁移行和补位行的组件、关系目标及反向索引保持一致。
    /// </summary>
    [Fact]
    public void RemoveRelations_PartialThenEmptyIntersection_PreservesBothRows()
    {
        using var world = new World();
        var first = world.CreateEntity(new TestPosition { X = 1 });
        var last = world.CreateEntity(new TestPosition { X = 2 });
        var parent = world.CreateEntity();
        var owner = world.CreateEntity();
        world.AddRelation<TestChildOf>(first, parent);
        world.AddRelation<TestOwnedBy>(first, owner);
        world.AddRelation<TestChildOf>(last, owner);
        world.AddRelation<TestOwnedBy>(last, parent);

        world.RemoveRelation<TestChildOf>(first);
        Assert.False(world.HasIncomingRelation<TestChildOf>(parent));
        Assert.True(world.TryGetRelationTarget<TestOwnedBy>(first, out var retained));
        Assert.Equal(owner, retained);
        Assert.True(world.HasIncomingRelation<TestOwnedBy>(owner));

        world.RemoveRelation<TestOwnedBy>(first);
        Assert.False(world.HasIncomingRelation<TestOwnedBy>(owner));
        Assert.False(world.TryGetRelationTarget<TestOwnedBy>(first, out _));
        Assert.False(world.TryGetRelationTarget<TestChildOf>(first, out _));
        Assert.Equal(1f, world.GetComponent<TestPosition>(first).X);
        Assert.Equal(2f, world.GetComponent<TestPosition>(last).X);
        Assert.True(world.TryGetRelationTarget<TestChildOf>(last, out var lastParent));
        Assert.Equal(owner, lastParent);
        Assert.True(world.TryGetRelationTarget<TestOwnedBy>(last, out var lastOwner));
        Assert.Equal(parent, lastOwner);
        Assert.True(world.HasIncomingRelation<TestChildOf>(owner));
        Assert.True(world.HasIncomingRelation<TestOwnedBy>(parent));
    }

    /// <summary>
    /// 验证反向存在查询区分关系类型和目标，并反映关系迁移与删除。
    /// </summary>
    [Fact]
    public void HasIncomingRelation_TracksMatchingTypeAndTarget()
    {
        using var world = new World();
        var source = world.CreateEntity();
        var target = world.CreateEntity();
        var other = world.CreateEntity();
        var context = new SystemUpdateContext(world.WCManager, world.EQManager, world.CommandBuffer,
            world.PJManager, world.EManager, world, 0f, 0d, 0UL);

        Assert.False(world.HasIncomingRelation<TestChildOf>(target));
        Assert.False(world.HasIncomingRelation(RelationType.Empty, target));
        Assert.False(world.HasIncomingRelation<TestChildOf>(default));
        world.AddRelation<TestOwnedBy>(source, target);
        Assert.False(world.HasIncomingRelation<TestChildOf>(target));

        world.AddRelation<TestChildOf>(source, target);
        Assert.True(world.HasIncomingRelation<TestChildOf>(target));
        Assert.True(context.HasIncomingRelation<TestChildOf>(target));
        Assert.True(context.HasIncomingRelation(RelationType.Create<TestOwnedBy>(), target));
        Assert.False(world.HasIncomingRelation<TestChildOf>(other));

        world.AddRelation<TestChildOf>(source, other);
        Assert.False(world.HasIncomingRelation<TestChildOf>(target));
        Assert.True(world.HasIncomingRelation<TestOwnedBy>(target));
        Assert.True(context.HasIncomingRelation<TestChildOf>(other));

        world.RemoveRelation<TestChildOf>(source);
        Assert.False(context.HasIncomingRelation<TestChildOf>(other));
    }
    [Fact]
    public void AddRelation_RoundTripsTarget()
    {
        using var world = new World();
        var child = world.CreateEntity();
        var parent = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent);

        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);
    }

    [Fact]
    public void AddRelation_OverwriteTarget_ReplacesValue()
    {
        using var world = new World();
        var child = world.CreateEntity();
        var parent1 = world.CreateEntity();
        var parent2 = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent1);
        world.AddRelation<TestChildOf>(child, parent2);

        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent2, target);
    }

    [Fact]
    public void AddRelation_TwoEntitiesSameArchetype_DifferentTargets_Isolated()
    {
        using var world = new World();
        var child1 = world.CreateEntity();
        var child2 = world.CreateEntity();
        var parent1 = world.CreateEntity();
        var parent2 = world.CreateEntity();

        // 两个子实体同 Archetype 起步，各自指向不同父实体：目标值按行隔离，互不影响
        world.AddRelation<TestChildOf>(child1, parent1);
        world.AddRelation<TestChildOf>(child2, parent2);

        Assert.True(world.TryGetRelationTarget<TestChildOf>(child1, out var target1));
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child2, out var target2));
        Assert.Equal(parent1, target1);
        Assert.Equal(parent2, target2);

        // 改写 child1 的目标不影响 child2
        world.AddRelation<TestChildOf>(child1, parent2);
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child2, out target2));
        Assert.Equal(parent2, target2);
    }

    [Fact]
    public void AddRelation_ThenAddComponent_MigratesAndKeepsRelation()
    {
        using var world = new World();
        var child = world.CreateEntity();
        var parent = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent);
        world.AddComponent(child, new TestPosition { X = 1, Y = 2 });

        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);

        var pos = world.GetComponent<TestPosition>(child);
        Assert.Equal(1f, pos.X);
        Assert.Equal(2f, pos.Y);
    }

    [Fact]
    public void RemoveComponent_WithRelation_KeepsRelation()
    {
        using var world = new World();
        var child = world.CreateEntity(new TestPosition { X = 3, Y = 4 });
        var parent = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent);
        world.RemoveComponent<TestPosition>(child);

        // 回归：RemoveComponent 迁移不得静默丢失关系
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);
    }

    [Fact]
    public void RemoveRelation_RemovesType()
    {
        using var world = new World();
        var child = world.CreateEntity();
        var parent = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent);
        world.RemoveRelation<TestChildOf>(child);

        Assert.False(world.TryGetRelationTarget<TestChildOf>(child, out _));
    }

    [Fact]
    public void GetEntitiesWithRelation_FiltersByTarget()
    {
        using var world = new World();
        var child1 = world.CreateEntity();
        var child2 = world.CreateEntity();
        var child3 = world.CreateEntity();
        var parent1 = world.CreateEntity();
        var parent2 = world.CreateEntity();

        world.AddRelation<TestChildOf>(child1, parent1);
        world.AddRelation<TestChildOf>(child2, parent1);
        world.AddRelation<TestChildOf>(child3, parent2);

        var childrenOfParent1 = new List<Entity>();
        foreach (var entity in world.GetEntitiesWithRelation<TestChildOf>(parent1))
            childrenOfParent1.Add(entity);

        Assert.Equal(2, childrenOfParent1.Count);
        Assert.Contains(child1, childrenOfParent1);
        Assert.Contains(child2, childrenOfParent1);
        Assert.DoesNotContain(child3, childrenOfParent1);
    }

    /// <summary>
    /// 验证其他目标的关系挪位时当前查询不漏项、不重复。
    /// </summary>
    /// <param name="remove">是否移除旧关系；否则在当前目标之前插入关系。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetEntitiesWithRelation_ContinuesAfterUnrelatedIndexShift(bool remove)
    {
        using var world = new World();
        var other = world.CreateEntity();
        var request = world.CreateEntity();
        var item = world.CreateEntity();
        var first = world.CreateEntity();
        var second = world.CreateEntity();
        var third = world.CreateEntity();

        if (remove) world.AddRelation<TestChildOf>(item, other);
        world.AddRelation<TestChildOf>(first, request);
        world.AddRelation<TestChildOf>(second, request);
        world.AddRelation<TestChildOf>(third, request);

        var entities = world.GetEntitiesWithRelation<TestChildOf>(request);
        Assert.True(entities.MoveNext());
        Assert.Equal(first, entities.Current);

        if (remove) world.RemoveRelation<TestChildOf>(item);
        else world.AddRelation<TestChildOf>(item, other);

        Assert.True(entities.MoveNext());
        Assert.Equal(second, entities.Current);
        Assert.True(entities.MoveNext());
        Assert.Equal(third, entities.Current);
        Assert.False(entities.MoveNext());
    }

    [Fact]
    public void TryGetRelationTarget_DeadTarget_IsAliveFalse()
    {
        using var world = new World();
        world.RegisterRelation<PolicyChild0>(RelationTargetDestroyPolicy.KeepDangling);
        var child = world.CreateEntity();
        var parent = world.CreateEntity();

        world.AddRelation<PolicyChild0>(child, parent);
        world.DestroyEntity(parent);

        // 悬挂目标：行内值保留，调用方以 IsAlive 惰性校验
        Assert.True(world.TryGetRelationTarget<PolicyChild0>(child, out var target));
        Assert.Equal(parent, target);
        Assert.False(world.EManager.IsAlive(target));
    }

    [Fact]
    public void EntityQuery_WithRelationType_OnlyMatchesEntitiesWithRelation()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var with1 = world.CreateEntity();
        var with2 = world.CreateEntity();
        var without1 = world.CreateEntity();
        var without2 = world.CreateEntity();

        world.AddRelation<TestChildOf>(with1, parent);
        world.AddRelation<TestChildOf>(with2, parent);

        // 按关系类型查询（不含目标过滤）：只返回含该关系类型的实体
        var query = world.QueryBuilder().WithRelation<TestChildOf>().Build();

        var found = new List<Entity>();
        foreach (var entity in query)
            found.Add(entity);

        Assert.Equal(2, found.Count);
        Assert.Contains(with1, found);
        Assert.Contains(with2, found);
        Assert.DoesNotContain(without1, found);
        Assert.DoesNotContain(without2, found);
    }

    [Fact]
    public void EntityQuery_WithRelationType_AfterRemoveRelation_ExcludesEntity()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent);
        var query = world.QueryBuilder().WithRelation<TestChildOf>().Build();

        int before = 0;
        foreach (var entity in query)
            before++;
        Assert.Equal(1, before);

        world.RemoveRelation<TestChildOf>(child);

        int found = 0;
        foreach (var entity in query)
            found++;
        Assert.Equal(0, found);
    }

    [Fact]
    public void CreateEntityWithRelation_SetsTargetAtCreation()
    {
        using var world = new World();
        var parent = world.CreateEntity();

        var child = world.CreateEntityWithRelation<TestChildOf>(parent);

        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);

        // 复用同一 Archetype，同表实体目标互不影响
        var child2 = world.CreateEntityWithRelation<TestChildOf>(parent);
        Assert.True(world.TryGetRelationTarget<TestChildOf>(child2, out var target2));
        Assert.Equal(parent, target2);
    }

    [Fact]
    public void CommandBuffer_AddRemoveRelation_PlaybackApplies()
    {
        using var world = new World();
        var child = world.CreateEntity();
        var parent = world.CreateEntity();

        world.CommandBuffer.AddRelation<TestChildOf>(child, parent);
        world.PlaybackRecordedCommands();

        Assert.True(world.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);

        world.CommandBuffer.RemoveRelation<TestChildOf>(child);
        world.PlaybackRecordedCommands();

        Assert.False(world.TryGetRelationTarget<TestChildOf>(child, out _));
    }

    [Fact]
    public void CommandBuffer_AddRelation_VirtualChild_ResolvesToRealEntity()
    {
        using var world = new World();
        var parent = world.CreateEntity();

        // 虚拟实体（负 Id）由命令缓冲创建，回放时解析为真实实体
        var virtualChild = world.CommandBuffer.CreateEntity();
        world.CommandBuffer.AddRelation<TestChildOf>(virtualChild, parent);
        world.PlaybackRecordedCommands();

        int count = 0;
        Entity resolvedChild = default;
        foreach (var entity in world.QueryBuilder().WithRelation<TestChildOf>().Build())
        {
            count++;
            resolvedChild = entity;
        }

        Assert.Equal(1, count);
        Assert.False(resolvedChild.IsVirtual);
        Assert.True(world.TryGetRelationTarget<TestChildOf>(resolvedChild, out var target));
        Assert.Equal(parent, target);
    }

    [Fact]
    public void SystemUpdateContext_RelationQuery_WorksInSystemContext()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child = world.CreateEntity();
        var other = world.CreateEntity();
        world.AddRelation<TestChildOf>(child, parent);
        world.AddRelation<TestChildOf>(other, world.CreateEntity());

        // 模拟系统 OnUpdate 上下文（内部构造，测试程序集可见）
        var ctx = new SystemUpdateContext(world.WCManager, world.EQManager, world.CommandBuffer, world.PJManager, world.EManager, world, 0f, 0d, 0UL);

        int count = 0;
        foreach (var entity in ctx.GetEntitiesWithRelation<TestChildOf>(parent))
        {
            count++;
            Assert.Equal(child, entity);
        }
        Assert.Equal(1, count);

        Assert.True(ctx.TryGetRelationTarget<TestChildOf>(child, out var target));
        Assert.Equal(parent, target);
    }

    /// <summary>
    /// 验证销毁一半源实体后，反查准确返回其余存活实体且不重复。
    /// </summary>
    [Fact]
    public void GetEntitiesWithRelation_QueryThenDestroyHalf_QueryShrinks()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        const int count = 1000;
        var children = new Entity[count];
        for (int i = 0; i < count; i++)
        {
            children[i] = world.CreateEntity();
            world.AddRelation<TestChildOf>(children[i], parent);
        }

        // 先收集再销毁（遍历期间不允许结构变更，先收集是安全模式）
        var snapshot = new List<Entity>();
        foreach (var entity in world.GetEntitiesWithRelation<TestChildOf>(parent))
            snapshot.Add(entity);
        Assert.Equal(children.OrderBy(entity => entity.Id), snapshot.OrderBy(entity => entity.Id));

        for (int i = 0; i < count / 2; i++)
        {
            world.DestroyEntity(snapshot[i]);
            Assert.False(world.IsAlive(snapshot[i]));
        }

        var remaining = new List<Entity>();
        foreach (var entity in world.GetEntitiesWithRelation<TestChildOf>(parent))
        {
            Assert.True(world.IsAlive(entity));
            remaining.Add(entity);
        }
        Assert.Equal(snapshot.Skip(count / 2).OrderBy(entity => entity.Id),
            remaining.OrderBy(entity => entity.Id));
    }

    /// <summary>
    /// 验证全部已创建源实体均被准确反查并销毁，随后反查为空。
    /// </summary>
    [Fact]
    public void GetEntitiesWithRelation_DestroyAllQueried_EmptyResult()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        const int count = 500;
        var children = new Entity[count];
        for (int i = 0; i < count; i++)
        {
            children[i] = world.CreateEntity();
            world.AddRelation<TestChildOf>(children[i], parent);
        }

        var snapshot = new List<Entity>();
        foreach (var entity in world.GetEntitiesWithRelation<TestChildOf>(parent))
            snapshot.Add(entity);
        Assert.Equal(children.OrderBy(entity => entity.Id), snapshot.OrderBy(entity => entity.Id));

        foreach (var entity in snapshot)
            world.DestroyEntity(entity);

        Assert.All(children, child => Assert.False(world.IsAlive(child)));
        Assert.True(world.IsAlive(parent));
        Assert.False(world.GetEntitiesWithRelation<TestChildOf>(parent).MoveNext());
    }

    [Fact]
    public void GetEntitiesWithRelation_DeadTarget_StillReturnsStaleEntities()
    {
        using var world = new World();
        world.RegisterRelation<PolicyChild1>(RelationTargetDestroyPolicy.KeepDangling);
        var parent = world.CreateEntity();
        var child = world.CreateEntity();
        world.AddRelation<PolicyChild1>(child, parent);

        world.DestroyEntity(parent);

        // 悬挂语义固化：行内目标值不清除，按目标查询仍会返回指向已销毁目标的实体，
        // 调用方应对结果逐个 IsAlive 校验（与 TryGetRelationTarget 的惰性语义一致）。
        var found = new List<Entity>();
        foreach (var entity in world.GetEntitiesWithRelation<PolicyChild1>(parent))
            found.Add(entity);

        Assert.Single(found);
        Assert.Equal(child, found[0]);
        Assert.False(world.EManager.IsAlive(parent));
    }

    [Fact]
    public void GetEntitiesWithRelationMask_FiltersTheSameTarget()
    {
        using var world = new World();
        var target = world.CreateEntity();
        var otherTarget = world.CreateEntity();
        var both = world.CreateEntity();
        var childOnly = world.CreateEntity();
        var ownerOnly = world.CreateEntity();
        var elsewhere = world.CreateEntity();

        world.AddRelation<TestChildOf>(both, target);
        world.AddRelation<TestOwnedBy>(both, target);
        world.AddRelation<TestChildOf>(childOnly, target);
        world.AddRelation<TestOwnedBy>(childOnly, otherTarget);
        world.AddRelation<TestOwnedBy>(ownerOnly, target);
        world.AddRelation<TestChildOf>(elsewhere, otherTarget);

        RelationMask mask = default;
        mask.Add<TestChildOf>();
        mask.Add<TestOwnedBy>();
        var found = new List<Entity>();
        foreach (var source in world.GetEntitiesWithAllRelations(mask, target))
            found.Add(source);

        Assert.Equal(both, Assert.Single(found));
        Assert.False(world.GetEntitiesWithAllRelations(RelationMask.Empty, target).MoveNext());
    }

    /// <summary>
    /// 验证正向查询枚举同一来源的每种关系，并区分同原型的不同行。
    /// </summary>
    [Fact]
    public void GetOutgoingRelations_ReadsAllTypesFromSourceRow()
    {
        using var world = new World();
        var first = world.CreateEntity();
        var second = world.CreateEntity();
        var target = world.CreateEntity();
        var other = world.CreateEntity();

        world.AddRelation<TestChildOf>(first, target);
        world.AddRelation<TestOwnedBy>(first, target);
        world.AddRelation<TestChildOf>(second, other);
        world.AddRelation<TestOwnedBy>(second, target);

        int count = 0;
        RelationMask seen = default;
        foreach (var (relationType, relationTarget) in world.GetOutgoingRelations(first))
        {
            Assert.True(relationType == RelationType.Create<TestChildOf>() ||
                relationType == RelationType.Create<TestOwnedBy>());
            Assert.False(seen.On(relationType));
            seen.Add(relationType);
            Assert.Equal(target, relationTarget);
            count++;
        }
        Assert.True(seen.On<TestChildOf>());
        Assert.True(seen.On<TestOwnedBy>());
        Assert.Equal(2, count);

        var context = new SystemUpdateContext(world.WCManager, world.EQManager, world.CommandBuffer,
            world.PJManager, world.EManager, world, 0f, 0d, 0UL);

        count = 0;
        seen = default;
        foreach (var (relationType, relationTarget) in context.GetOutgoingRelations(second))
        {
            Assert.True(relationType == RelationType.Create<TestChildOf>() ||
                relationType == RelationType.Create<TestOwnedBy>());
            Assert.False(seen.On(relationType));
            seen.Add(relationType);
            Assert.Equal(relationType == RelationType.Create<TestChildOf>() ? other : target,
                relationTarget);
            count++;
        }
        Assert.True(seen.On<TestChildOf>());
        Assert.True(seen.On<TestOwnedBy>());
        Assert.Equal(2, count);
        Assert.False(world.GetOutgoingRelations(target).MoveNext());
        Assert.False(world.GetOutgoingRelations(default).MoveNext());
    }

    /// <summary>
    /// 验证正向查询保留悬挂目标版本，并在关系移除后返回空结果。
    /// </summary>
    [Fact]
    public void GetOutgoingRelations_PreservesDanglingTargetAndTracksRemoval()
    {
        using var world = new World();
        var source = world.CreateEntity();
        var target = world.CreateEntity();
        world.RegisterRelation<RetainedRelation>(RelationTargetDestroyPolicy.KeepDangling);
        world.AddRelation<RetainedRelation>(source, target);
        world.DestroyEntity(target);
        var replacement = world.CreateEntity();

        Assert.Equal(target.Id, replacement.Id);
        Assert.NotEqual(target.Version, replacement.Version);

        var relations = world.GetOutgoingRelations(source);
        Assert.True(relations.MoveNext());
        Assert.Equal(RelationType.Create<RetainedRelation>(), relations.Current.RelationType);
        Assert.Equal(target, relations.Current.Target);
        Assert.False(relations.MoveNext());

        world.RemoveRelation<RetainedRelation>(source);
        Assert.False(world.GetOutgoingRelations(source).MoveNext());
        world.DestroyEntity(source);
        Assert.False(world.GetOutgoingRelations(source).MoveNext());
    }

    /// <summary>
    /// 验证跨分块原型行的正向关系读取，以及原型迁移和关系改写后的正反查一致性。
    /// </summary>
    [Fact]
    public void GetOutgoingRelations_TracksChunkRowsMigrationAndReverseIndex()
    {
        using var world = new World();
        var target = world.CreateEntity();
        var other = world.CreateEntity();
        var newTarget = world.CreateEntity();
        var sources = new Entity[Settings.GetNextArchetypeChunkSize(0) + 1];

        for (int i = 0; i < sources.Length; i++)
        {
            var source = world.CreateEntity(new TestPosition { X = i, Y = i });
            world.AddRelation<TestChildOf>(source, i % 2 == 0 ? target : other);
            world.AddRelation<TestOwnedBy>(source, other);
            sources[i] = source;
        }

        // 检查首个分块及下一分块各行，确保含普通组件的原型关系读取正确。
        for (int i = 0; i < sources.Length; i++)
        {
            RelationMask seen = default;
            foreach (var (type, relationTarget) in world.GetOutgoingRelations(sources[i]))
            {
                Assert.False(seen.On(type));
                seen.Add(type);
                if (type == RelationType.Create<TestChildOf>())
                    Assert.Equal(i % 2 == 0 ? target : other, relationTarget);
                else
                {
                    Assert.Equal(RelationType.Create<TestOwnedBy>(), type);
                    Assert.Equal(other, relationTarget);
                }
            }
            Assert.True(seen.On<TestChildOf>());
            Assert.True(seen.On<TestOwnedBy>());
            Assert.Equal(2, seen.RelationCount);
        }

        // 先迁移首行使末行可能挪位，再改写末行的关系。
        world.RemoveComponent<TestPosition>(sources[0]);
        var last = sources[^1];
        world.AddRelation<TestChildOf>(last, newTarget);
        world.RemoveRelation<TestOwnedBy>(last);

        var outgoing = world.GetOutgoingRelations(last);
        Assert.True(outgoing.MoveNext());
        Assert.Equal(RelationType.Create<TestChildOf>(), outgoing.Current.RelationType);
        Assert.Equal(newTarget, outgoing.Current.Target);
        Assert.False(outgoing.MoveNext());

        var incoming = world.GetIncomingRelations(newTarget);
        Assert.True(incoming.MoveNext());
        Assert.Equal(last, incoming.Current.Source);
        Assert.True(incoming.Current.Relations.On<TestChildOf>());
        Assert.Equal(1, incoming.Current.Relations.RelationCount);
        Assert.False(incoming.MoveNext());
        Assert.False(world.TryGetRelations(last, target, out _));
        Assert.False(world.TryGetRelations(last, other, out _));
        foreach (var (source, _) in world.GetIncomingRelations(target))
            Assert.NotEqual(last, source);
        foreach (var (source, _) in world.GetIncomingRelations(other))
            Assert.NotEqual(last, source);
    }

    /// <summary>
    /// 验证来源实体编号复用时正向枚举不会读取新实体，且枚举器副本拥有独立进度。
    /// </summary>
    [Fact]
    public void GetOutgoingRelations_RejectsReusedSourceAndCopiesCursor()
    {
        using var world = new World();
        var source = world.CreateEntity();
        var target = world.CreateEntity();
        var other = world.CreateEntity();

        world.AddRelation<TestChildOf>(source, target);
        world.DestroyEntity(source);
        var replacement = world.CreateEntity();
        Assert.Equal(source.Id, replacement.Id);
        Assert.NotEqual(source.Version, replacement.Version);

        world.AddRelation<TestChildOf>(replacement, target);
        world.AddRelation<TestOwnedBy>(replacement, other);

        Assert.False(world.GetOutgoingRelations(source).MoveNext());
        var first = world.GetOutgoingRelations(replacement);
        var second = first.GetEnumerator();
        Assert.True(first.MoveNext());
        var firstItem = first.Current;
        Assert.True(second.MoveNext());
        Assert.Equal(firstItem, second.Current);
        Assert.True(first.MoveNext());
        Assert.NotEqual(firstItem.RelationType, first.Current.RelationType);
        Assert.True(second.MoveNext());
        Assert.Equal(first.Current, second.Current);
        Assert.False(first.MoveNext());
        Assert.False(second.MoveNext());
    }

    /// <summary>
    /// 验证每个来源实体恰好出现一次，且返回其指向目标的全部关系掩码。
    /// </summary>
    [Fact]
    public void GetIncomingRelations_ReturnsAllTypesForEachSource()
    {
        using var world = new World();
        var target = world.CreateEntity();
        var other = world.CreateEntity();
        var first = world.CreateEntity();
        var second = world.CreateEntity();
        world.AddRelation<TestChildOf>(first, target);
        world.AddRelation<TestOwnedBy>(first, target);
        world.AddRelation<TestChildOf>(second, target);
        world.AddRelation<TestOwnedBy>(second, other);

        var seen = new HashSet<Entity>();
        foreach (var (source, relations) in world.GetIncomingRelations(target))
        {
            Assert.True(source == first || source == second);
            Assert.True(seen.Add(source));
            Assert.True(relations.On<TestChildOf>());
            Assert.Equal(source == first, relations.On<TestOwnedBy>());
            Assert.Equal(source == first ? 2 : 1, relations.RelationCount);
        }
        Assert.Equal(2, seen.Count);
        Assert.Contains(first, seen);
        Assert.Contains(second, seen);
        Assert.False(world.GetIncomingRelations(first).MoveNext());
    }

    [Fact]
    public void IncomingRelations_UnorderedInsertAndMiddleRemovalPreserveTargetRanges()
    {
        using var world = new World();
        var target = world.CreateEntity();
        var other = world.CreateEntity();
        var first = world.CreateEntity();
        var middle = world.CreateEntity();
        var last = world.CreateEntity();

        world.AddRelation<TestOwnedBy>(last, other);
        world.AddRelation<TestChildOf>(middle, target);
        world.AddRelation<TestChildOf>(last, target);
        world.AddRelation<TestChildOf>(first, target);
        world.AddRelation<TestOwnedBy>(middle, target);

        world.RemoveRelation<TestChildOf>(middle);
        Assert.True(world.TryGetRelations(middle, target, out var mask));
        Assert.True(mask.On<TestOwnedBy>());
        Assert.False(mask.On<TestChildOf>());
        world.RemoveRelation<TestOwnedBy>(middle);
        Assert.False(world.TryGetRelations(middle, target, out _));

        var items = world.GetChildren(target);
        Assert.True(items.MoveNext());
        Assert.Equal(first, items.Current);
        Assert.True(items.MoveNext());
        Assert.Equal(last, items.Current);
        Assert.False(items.MoveNext());
        Assert.True(world.TryGetRelations(last, other, out _));
    }

    [Fact]
    public void TryGetRelations_ReadsOnlyTheRequestedDirectionAndTracksRemoval()
    {
        using var world = new World();
        var source = world.CreateEntity();
        var target = world.CreateEntity();
        world.AddRelation<TestChildOf>(source, target);
        world.AddRelation<TestOwnedBy>(source, target);

        Assert.True(world.TryGetRelations(source, target, out var forward));
        Assert.True(forward.On<TestChildOf>());
        Assert.True(forward.On<TestOwnedBy>());
        Assert.False(world.TryGetRelations(target, source, out var reverse));
        Assert.True(reverse.IsEmpty);

        world.RemoveRelation<TestChildOf>(source);
        Assert.True(world.TryGetRelations(source, target, out var remaining));
        Assert.False(remaining.On<TestChildOf>());
        Assert.True(remaining.On<TestOwnedBy>());
        world.RemoveRelation<TestOwnedBy>(source);
        Assert.False(world.TryGetRelations(source, target, out var empty));
        Assert.True(empty.IsEmpty);
    }

    [Fact]
    public void ReverseRelationQuery_KeepsReusedTargetIdsAndVersionsSeparate()
    {
        using var world = new World();
        var oldTarget = world.CreateEntity();
        var oldSource = world.CreateEntity();
        var newSource = world.CreateEntity();
        world.RegisterRelation<RetainedRelation>(RelationTargetDestroyPolicy.KeepDangling);
        world.AddRelation<RetainedRelation>(oldSource, oldTarget);

        world.DestroyEntity(oldTarget);
        var newTarget = world.CreateEntity();
        Assert.Equal(oldTarget.Id, newTarget.Id);
        Assert.NotEqual(oldTarget.Version, newTarget.Version);
        world.AddRelation<TestChildOf>(newSource, newTarget);
        world.AddRelation<TestOwnedBy>(newSource, newTarget);
        world.RemoveRelation<TestChildOf>(newSource);

        var oldItems = world.GetIncomingRelations(oldTarget);
        Assert.True(oldItems.MoveNext());
        Assert.Equal(oldSource, oldItems.Current.Source);
        Assert.True(oldItems.Current.Relations.On<RetainedRelation>());
        Assert.False(oldItems.MoveNext());

        var newItems = world.GetIncomingRelations(newTarget);
        Assert.True(newItems.MoveNext());
        Assert.Equal(newSource, newItems.Current.Source);
        Assert.True(newItems.Current.Relations.On<TestOwnedBy>());
        Assert.False(newItems.Current.Relations.On<TestChildOf>());
        Assert.False(newItems.MoveNext());
        Assert.False(world.TryGetRelations(newSource, oldTarget, out _));
        Assert.False(world.TryGetRelations(oldSource, newTarget, out _));
    }

    private struct RetainedRelation;

    [Fact]
    public void DestroyPolicy_IsSharedAcrossWorldsAndReadableFromRelationType()
    {
        using var first = new World();
        using var second = new World();
        var relation = RelationType.Create<SharedDestroyRelation>(RelationTargetDestroyPolicy.CascadeDestroy);

        Assert.Equal(RelationTargetDestroyPolicy.CascadeDestroy, relation.DestroyPolicy);
        var firstTarget = first.CreateEntity();
        var firstSource = first.CreateEntityWithRelation<SharedDestroyRelation>(firstTarget);
        var secondTarget = second.CreateEntity();
        var secondSource = second.CreateEntityWithRelation<SharedDestroyRelation>(secondTarget);

        first.DestroyEntity(firstTarget);
        second.DestroyEntity(secondTarget);

        Assert.False(first.EManager.IsAlive(firstSource));
        Assert.False(second.EManager.IsAlive(secondSource));
    }

    private struct SharedDestroyRelation;

    private struct PolicyChild0;
    private struct PolicyChild1;
    private struct PolicyChild2;
    private struct PolicyOwner2;
    private struct PolicyChild3;
    private struct PolicyOwner3;
    private struct PolicyChild4;

    [Fact]
    public void RegisteredPoliciesOverrideCascadeFallbackAndCanBeReplaced()
    {
        using var world = new World();
        world.RegisterRelation<PolicyChild2>(RelationTargetDestroyPolicy.CascadeDestroy);
        world.RegisterRelation<PolicyChild2>(RelationTargetDestroyPolicy.RemoveRelation);
        world.RegisterRelation<PolicyOwner2>(RelationTargetDestroyPolicy.KeepDangling);
        var target = world.CreateEntity();
        var source = world.CreateEntity();
        world.AddRelation<PolicyChild2>(source, target);
        world.AddRelation<PolicyOwner2>(source, target);

        world.DestroyEntity(target, cascade: true);

        Assert.True(world.EManager.IsAlive(source));
        Assert.False(world.TryGetRelationTarget<PolicyChild2>(source, out _));
        Assert.True(world.TryGetRelationTarget<PolicyOwner2>(source, out var dangling));
        Assert.Equal(target, dangling);
    }

    [Fact]
    public void RegisteredCascadeTakesPrecedenceOverKeepOnTheSameEdge()
    {
        using var world = new World();
        world.RegisterRelation<PolicyChild3>(RelationTargetDestroyPolicy.CascadeDestroy);
        world.RegisterRelation<PolicyOwner3>(RelationTargetDestroyPolicy.KeepDangling);
        var target = world.CreateEntity();
        var source = world.CreateEntity();
        world.AddRelation<PolicyChild3>(source, target);
        world.AddRelation<PolicyOwner3>(source, target);

        world.DestroyEntity(target, cascade: false);

        Assert.False(world.EManager.IsAlive(source));
    }

    [Fact]
    public void DestroyEntity_DetachesEveryIncomingEdgeWithoutSkipping()
    {
        using var world = new World();
        world.RegisterRelation<PolicyChild4>(RelationTargetDestroyPolicy.RemoveRelation);
        var target = world.CreateEntity();
        var first = world.CreateEntity();
        var second = world.CreateEntity();
        var third = world.CreateEntity();
        world.AddRelation<PolicyChild4>(first, target);
        world.AddRelation<PolicyChild4>(second, target);
        world.AddRelation<PolicyChild4>(third, target);

        world.DestroyEntity(target);

        Assert.True(world.EManager.IsAlive(first));
        Assert.True(world.EManager.IsAlive(second));
        Assert.True(world.EManager.IsAlive(third));
        Assert.False(world.TryGetRelationTarget<PolicyChild4>(first, out _));
        Assert.False(world.TryGetRelationTarget<PolicyChild4>(second, out _));
        Assert.False(world.TryGetRelationTarget<PolicyChild4>(third, out _));
        Assert.False(world.GetChildren(target).MoveNext());
    }

    [Fact]
    public void GetChildren_ReturnsEntitiesTargetingEntity()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child1 = world.CreateEntity();
        var child2 = world.CreateEntity();
        var other = world.CreateEntity();
        var outsider = world.CreateEntity();

        world.AddRelation<TestChildOf>(child1, parent);
        world.AddRelation<TestChildOf>(child2, parent);
        world.AddRelation<TestChildOf>(other, outsider);

        var children = new List<Entity>();
        foreach (var entity in world.GetChildren(parent))
            children.Add(entity);

        Assert.Equal(2, children.Count);
        Assert.Contains(child1, children);
        Assert.Contains(child2, children);
        Assert.DoesNotContain(other, children);
    }

    [Fact]
    public void GetChildren_SameEntityMultipleRelationTypes_AddedOnce()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child = world.CreateEntity();

        world.AddRelation<TestChildOf>(child, parent);
        world.AddRelation<TestOwnedBy>(child, parent);

        var children = new List<Entity>();
        foreach (var entity in world.GetChildren(parent))
            children.Add(entity);

        Assert.Single(children);
        Assert.Equal(child, children[0]);
    }

    [Fact]
    public void DestroyEntity_CascadeTrue_DeletesChildren()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child = world.CreateEntity();
        world.AddRelation<TestChildOf>(child, parent);

        world.DestroyEntity(parent, cascade: true);

        Assert.False(world.EManager.IsAlive(parent));
        Assert.False(world.EManager.IsAlive(child));
    }

    [Fact]
    public void DestroyEntity_CascadeTrue_RecursiveMultiLevel()
    {
        using var world = new World();
        var a = world.CreateEntity();
        var b = world.CreateEntity();
        var c = world.CreateEntity();
        world.AddRelation<TestChildOf>(b, a);
        world.AddRelation<TestChildOf>(c, b);

        world.DestroyEntity(a, cascade: true);

        Assert.False(world.EManager.IsAlive(a));
        Assert.False(world.EManager.IsAlive(b));
        Assert.False(world.EManager.IsAlive(c));
    }

    [Fact]
    public void DestroyEntity_CascadeTrue_Cycle_TerminatesAndDeletesBoth()
    {
        using var world = new World();
        var a = world.CreateEntity();
        var b = world.CreateEntity();
        world.AddRelation<TestChildOf>(a, b);
        world.AddRelation<TestChildOf>(b, a);

        world.DestroyEntity(a, cascade: true);

        Assert.False(world.EManager.IsAlive(a));
        Assert.False(world.EManager.IsAlive(b));
    }

    [Fact]
    public void DestroyEntity_CascadeTrue_Batch_DeletesChildrenOfAll()
    {
        using var world = new World();
        var p1 = world.CreateEntity();
        var p2 = world.CreateEntity();
        var c1 = world.CreateEntity();
        var c2 = world.CreateEntity();
        world.AddRelation<TestChildOf>(c1, p1);
        world.AddRelation<TestChildOf>(c2, p2);

        world.DestroyEntity(new[] { p1, p2 }.AsSpan(), cascade: true);

        Assert.False(world.EManager.IsAlive(p1));
        Assert.False(world.EManager.IsAlive(p2));
        Assert.False(world.EManager.IsAlive(c1));
        Assert.False(world.EManager.IsAlive(c2));
    }

    [Fact]
    public void DestroyEntity_CascadeFalse_KeepsChildrenAlive()
    {
        using var world = new World();
        var parent = world.CreateEntity();
        var child = world.CreateEntity();
        world.AddRelation<TestChildOf>(child, parent);

        world.DestroyEntity(parent);

        Assert.False(world.EManager.IsAlive(parent));
        Assert.True(world.EManager.IsAlive(child));
    }
}
