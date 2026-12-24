using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using Xunit;

namespace ECSTest;

/// <summary>
/// 双组件 <see cref="EntityQuery{T1,T2}" /> 的计数与按行修改。
/// </summary>
public sealed class WorldQueryTwoComponentTests
{
    /// <summary>
    /// 委托遍历签名：按引用传递两个组件。
    /// </summary>
    /// <param name="position">位置组件。</param>
    /// <param name="velocity">速度组件。</param>
    private delegate void TwoComponentQuery(ref TestPosition position, ref TestVelocity velocity);

    /// <summary>
    /// 验证双组件委托按引用修改指定实体的组件并保留未修改字段。
    /// </summary>
    [Fact]
    public void Query_Delegate_UpdatesComponentsViaRef()
    {
        using var world = new World();
        var entity = world.CreateEntity(
            new TestPosition { X = 1, Y = 2 },
            new TestVelocity { Dx = 10, Dy = 20 });

        world.Query<TestPosition, TestVelocity>().Query<TwoComponentQuery>((ref TestPosition p, ref TestVelocity v) =>
        {
            p.X += 100;
            v.Dx += 1;
        });

        var position = world.GetComponent<TestPosition>(entity);
        var velocity = world.GetComponent<TestVelocity>(entity);
        Assert.Equal(101f, position.X);
        Assert.Equal(2f, position.Y);
        Assert.Equal(11f, velocity.Dx);
        Assert.Equal(20f, velocity.Dy);
    }

    /// <summary>
    /// 验证仅实体委托恰好访问每个实际创建的实体一次。
    /// </summary>
    [Fact]
    public void Query_EntityOnlyDelegate_VisitsAllEntities()
    {
        using var world = new World();
        var first = world.CreateEntity(new TestPosition());
        var second = world.CreateEntity(new TestPosition());

        var found = new List<Entity>();
        world.QueryBuilder().Build().Query<Action<Entity>>(found.Add);

        Assert.Equal(2, found.Count);
        Assert.Contains(first, found);
        Assert.Contains(second, found);
    }

    /// <summary>
    /// 验证双组件查询逐行对应实体，并保留组件未修改的字段。
    /// </summary>
    [Fact]
    public void Query_TwoComponents_CountAndMutation()
    {
        using var world = new World();
        var first = world.CreateEntity(
            new TestPosition { X = 1, Y = 2 },
            new TestVelocity { Dx = 10, Dy = 20 });
        var second = world.CreateEntity(
            new TestPosition { X = 3, Y = 4 },
            new TestVelocity { Dx = -1, Dy = 0 });

        var q = world.Query<TestPosition, TestVelocity>();
        Assert.Equal(2, q.Count);

        foreach (EntityQueryRow<TestPosition, TestVelocity> row in q)
        {
            row.Deconstruct(out RefRW<TestPosition> p, out RefRW<TestVelocity> v);
            p.Value.X += 100;
            v.Value.Dx += 1;
        }

        Assert.Equal(101f, world.GetComponent<TestPosition>(first).X);
        Assert.Equal(2f, world.GetComponent<TestPosition>(first).Y);
        Assert.Equal(11f, world.GetComponent<TestVelocity>(first).Dx);
        Assert.Equal(20f, world.GetComponent<TestVelocity>(first).Dy);
        Assert.Equal(103f, world.GetComponent<TestPosition>(second).X);
        Assert.Equal(4f, world.GetComponent<TestPosition>(second).Y);
        Assert.Equal(0f, world.GetComponent<TestVelocity>(second).Dx);
        Assert.Equal(0f, world.GetComponent<TestVelocity>(second).Dy);
    }

    /// <summary>
    /// 验证双组件筛选只修改匹配实体，排除实体及其组件保持原值。
    /// </summary>
    [Fact]
    public void Query_TwoComponents_CountAndMutationAndNone()
    {
        using var world = new World();
        var first = world.CreateEntity(
            new TestPosition { X = 1, Y = 2 },
            new TestVelocity { Dx = 10, Dy = 20 });
        var second = world.CreateEntity(
            new TestPosition { X = 3, Y = 4 },
            new TestVelocity { Dx = -1, Dy = 0 });
        var excluded = world.CreateEntity(
            new TestPosition { X = 5, Y = 6 },
            new TestVelocity { Dx = 7, Dy = 8 },
            new TestHealth { Value = 100 });

        var q = world.QueryBuilder()
            .WithAll<TestPosition>()
            .WithAll<TestVelocity>()
            .WithNone<TestHealth>()
            .Build<TestPosition, TestVelocity>();
        Assert.Equal(2, q.Count);

        foreach (EntityQueryRow<TestPosition, TestVelocity> row in q)
        {
            row.Deconstruct(out RefRW<TestPosition> p, out RefRW<TestVelocity> v);
            p.Value.X += 100;
            v.Value.Dx += 1;
        }

        Assert.Equal(101f, world.GetComponent<TestPosition>(first).X);
        Assert.Equal(2f, world.GetComponent<TestPosition>(first).Y);
        Assert.Equal(11f, world.GetComponent<TestVelocity>(first).Dx);
        Assert.Equal(20f, world.GetComponent<TestVelocity>(first).Dy);
        Assert.Equal(103f, world.GetComponent<TestPosition>(second).X);
        Assert.Equal(4f, world.GetComponent<TestPosition>(second).Y);
        Assert.Equal(0f, world.GetComponent<TestVelocity>(second).Dx);
        Assert.Equal(0f, world.GetComponent<TestVelocity>(second).Dy);
        Assert.Equal(5f, world.GetComponent<TestPosition>(excluded).X);
        Assert.Equal(6f, world.GetComponent<TestPosition>(excluded).Y);
        Assert.Equal(7f, world.GetComponent<TestVelocity>(excluded).Dx);
        Assert.Equal(8f, world.GetComponent<TestVelocity>(excluded).Dy);
        Assert.Equal(100, world.GetComponent<TestHealth>(excluded).Value);
    }
}
