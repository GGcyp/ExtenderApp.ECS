#if DEBUG
using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证调试模式下查询对实体段结构变更和组件值写入的处理。
/// </summary>
public sealed class QuerySegmentVersionTests
{
    /// <summary>
    /// 验证纯实体查询在当前段新增实体后拒绝继续遍历。
    /// </summary>
    [Fact]
    public void EntityQuery_AppendToCurrentSegment_ThrowsOnNextMove()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition());
        var rows = world.QueryBuilder().WithAll<TestPosition>().Build().GetEnumerator();
        Assert.True(rows.MoveNext());

        world.CreateEntity(new TestPosition());

        Assert.Throws<InvalidOperationException>(() => rows.MoveNext());
    }

    /// <summary>
    /// 验证删除当前实体并由末行补位后，查询不能继续推进。
    /// </summary>
    [Fact]
    public void TypedQuery_SwapRemove_ThrowsOnNextMove()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition());
        world.CreateEntity(new TestPosition());
        var rows = world.Query<TestPosition>().GetEnumerator();
        Assert.True(rows.MoveNext());

        world.DestroyEntity((Entity)rows.Current);

        Assert.Throws<InvalidOperationException>(() => rows.MoveNext());
    }

    /// <summary>
    /// 验证双组件查询在当前段被清空后抛出异常，避免组件列提前结束遍历。
    /// </summary>
    [Fact]
    public void TwoComponentQuery_RemoveOnlyEntity_ThrowsOnNextMove()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition(), new TestVelocity());
        var rows = world.Query<TestPosition, TestVelocity>().GetEnumerator();
        Assert.True(rows.MoveNext());

        world.DestroyEntity(entity);

        Assert.Throws<InvalidOperationException>(() => rows.MoveNext());
    }

    /// <summary>
    /// 验证添加组件导致当前实体迁移时，原段仍有实体也会触发版本检查。
    /// </summary>
    [Fact]
    public void TypedQuery_MigrateEntity_ThrowsOnNextMove()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition());
        world.CreateEntity(new TestPosition());
        var rows = world.Query<TestPosition>().GetEnumerator();
        Assert.True(rows.MoveNext());

        world.AddComponent((Entity)rows.Current, new TestVelocity());

        Assert.Throws<InvalidOperationException>(() => rows.MoveNext());
    }

    /// <summary>
    /// 验证普通查询的引用委托删除唯一实体后，结构检查应先于组件写回。
    /// </summary>
    [Fact]
    public void TypedDelegate_RemoveOnlyEntity_ThrowsBeforeWriteBack()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition());
        var query = world.Query<TestPosition>();

        var error = Assert.Throws<InvalidOperationException>(() =>
            query.Query<JobForEach<TestPosition>>((ref TestPosition position) => world.DestroyEntity(entity)));

        Assert.Contains("遍历期间实体段", error.Message);
    }

    /// <summary>
    /// 验证作业分区的纯实体枚举器在删除唯一实体后拒绝推进。
    /// </summary>
    [Fact]
    public void JobEntityQuery_RemoveOnlyEntity_ThrowsOnNextMove()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition());
        var query = world.QueryBuilder().WithAll<TestPosition>().Build();
        var rows = new JobEntityQuery(query.Core.GetArchetypeSegmentHead()!.Archetype).GetEnumerator();
        Assert.True(rows.MoveNext());

        world.DestroyEntity(rows.Current);

        Assert.Throws<InvalidOperationException>(() => rows.MoveNext());
    }

    /// <summary>
    /// 验证在主线程直接遍历作业分区时，删除唯一实体会触发分区枚举器的检查。
    /// </summary>
    [Fact]
    public void JobQuery_RemoveOnlyEntity_ThrowsAfterCallback()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition());
        var query = world.QueryBuilder().WithAll<TestPosition>().Build();
        var job = new JobEntityQuery(query.Core.GetArchetypeSegmentHead()!.Archetype);

        var error = Assert.Throws<InvalidOperationException>(() =>
            job.ForEach<TestPosition>((ref TestPosition position) => world.DestroyEntity(entity)));

        Assert.Contains("遍历期间实体段", error.Message);
    }

    /// <summary>
    /// 验证通过可写引用和世界接口修改组件值后，所有行均能遍历且修改生效。
    /// </summary>
    [Fact]
    public void TwoComponentQuery_WriteValues_VisitsEveryEntity()
    {
        using var world = new World();
        var first = world.CreateEntity(new TestPosition { X = 1 }, new TestVelocity());
        var second = world.CreateEntity(new TestPosition { X = 2 }, new TestVelocity());
        int count = 0;

        foreach (var row in world.Query<TestPosition, TestVelocity>())
        {
            row.Deconstruct(out RefRW<TestPosition> position, out _, out Entity entity);
            position.Value.X += 10;
            world.SetComponent(entity, new TestVelocity { Dx = position.Value.X });
            count++;
        }

        Assert.Equal(2, count);
        Assert.Equal(11f, world.GetComponent<TestPosition>(first).X);
        Assert.Equal(12f, world.GetComponent<TestPosition>(second).X);
        Assert.Equal(11f, world.GetComponent<TestVelocity>(first).Dx);
        Assert.Equal(12f, world.GetComponent<TestVelocity>(second).Dx);
    }
}
#endif
