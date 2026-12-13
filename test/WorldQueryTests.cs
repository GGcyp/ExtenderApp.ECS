using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using Xunit;

namespace ECSTest;

/// <summary>
/// 覆盖实体查询的计数、遍历与 <see cref="EntityQueryBuilder"/> 过滤条件。
/// </summary>
public sealed class WorldQueryTests
{
    [Fact]
    public void Query_Count_MatchesCreatedEntities()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition { X = 0, Y = 0 });
        world.CreateEntity(new TestPosition { X = 1, Y = 1 });
        world.CreateEntity(new TestVelocity()); // 不含 Position

        var q = world.Query<TestPosition>();
        Assert.Equal(2, q.Count);
    }

    [Fact]
    public void Foreach_Query_ModifiesComponentViaRefRw()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition { X = 1, Y = 2 });

        foreach (EntityQueryRow<TestPosition> row in world.Query<TestPosition>())
        {
            row.Deconstruct(out RefRW<TestPosition> pos);
            pos.Value.X += 5;
        }

        // 再取实体：单实体场景直接重建查询遍历取第一行
        foreach (EntityQueryRow<TestPosition> row in world.Query<TestPosition>())
        {
            row.Deconstruct(out RefRW<TestPosition> pos);
            Assert.Equal(6f, pos.Value.X);
            Assert.Equal(2f, pos.Value.Y);
        }
    }

    [Fact]
    public void QueryBuilder_WithNone_ExcludesArchetype()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition { X = 0, Y = 0 });
        world.CreateEntity(
            new TestPosition { X = 1, Y = 1 },
            new TestVelocity { Dx = 0, Dy = 0 });

        EntityQuery<TestPosition> q = world.QueryBuilder()
            .WithAll<TestPosition>()
            .WithNone<TestVelocity>()
            .Build<TestPosition>();

        Assert.Equal(1, q.Count);
    }

    [Fact]
    public void DestroyEntitiesForQuery_RemovesMatches()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition());
        world.CreateEntity(new TestPosition());
        var q = world.Query<TestPosition>();
        Assert.Equal(2, q.Count);

        world.DestroyEntitiesForQuery(q);

        Assert.Equal(0, world.Query<TestPosition>().Count);
    }

    [Fact]
    public void Query_Without_ExcludesComponentFromMatch()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition { X = 1 });
        world.CreateEntity(new TestPosition { X = 2 }, new TestVelocity());

        EntityQuery<TestPosition> q = world.Query<TestPosition>().Without<TestVelocity>();
        Assert.Equal(1, q.Count);
    }

    [Fact]
    public void QueryBuilder_WithNoneOverlappingQueryOrAll_Throws()
    {
        using var world = new World();

        Assert.Throws<ArgumentException>(() =>
            world.QueryBuilder().WithAll<TestPosition>().WithNone<TestPosition>().Build<TestPosition>());
    }

    [Fact]
    public void Query_WithoutOverlappingQueryComponent_Throws()
    {
        using var world = new World();
        var q = world.Query<TestPosition>();

        Assert.Throws<ArgumentException>(() => q.Without<TestPosition>());
    }

    [Fact]
    public void Query_SixComponents_DeconstructModifiesInPlace()
    {
        using var world = new World();
        var e = world.CreateEntity(
            new TestPosition { X = 1 },
            new TestVelocity { Dx = 2 },
            new TestHealth { Value = 3 },
            new TestAgentContext { AgentId = 4 },
            new TestTag { Value = 5 });
        world.AddComponent(e, new TestBufferElement { Value = 6 });

        foreach (EntityQueryRow<TestPosition, TestVelocity, TestHealth, TestAgentContext, TestTag, TestBufferElement> row
                 in world.Query<TestPosition, TestVelocity, TestHealth, TestAgentContext, TestTag, TestBufferElement>())
        {
            row.Deconstruct(
                out RefRW<TestPosition> p,
                out RefRW<TestVelocity> v,
                out RefRW<TestHealth> h,
                out RefRW<TestAgentContext> a,
                out RefRW<TestTag> t,
                out RefRW<TestBufferElement> b);
            p.Value.X += 10;
            v.Value.Dx += 10;
            h.Value.Value += 10;
            a.Value.AgentId += 10;
            t.Value.Value += 10;
            b.Value.Value += 10;
        }

        Assert.Equal(11f, world.GetComponent<TestPosition>(e).X);
        Assert.Equal(12f, world.GetComponent<TestVelocity>(e).Dx);
        Assert.Equal(13, world.GetComponent<TestHealth>(e).Value);
        Assert.Equal(14, world.GetComponent<TestAgentContext>(e).AgentId);
        Assert.Equal(15, world.GetComponent<TestTag>(e).Value);
        Assert.Equal(16, world.GetComponent<TestBufferElement>(e).Value);
    }

    /// <summary>
    /// 六组件委托签名（主线程委托执行器按签名解析列）。
    /// </summary>
    private delegate void SixComponentDelegate(
        ref TestPosition p, ref TestVelocity v, ref TestHealth h,
        ref TestAgentContext a, ref TestTag t, ref TestBufferElement b);

    [Fact]
    public void Query_SixComponents_DelegateWritesBack()
    {
        using var world = new World();
        var e = world.CreateEntity(
            new TestPosition { X = 1 },
            new TestVelocity { Dx = 2 },
            new TestHealth { Value = 3 },
            new TestAgentContext { AgentId = 4 },
            new TestTag { Value = 5 });
        world.AddComponent(e, new TestBufferElement { Value = 6 });

        var q = world.QueryBuilder()
            .Build<TestPosition, TestVelocity, TestHealth, TestAgentContext, TestTag, TestBufferElement>();

        q.Query<SixComponentDelegate>(
            (ref TestPosition p, ref TestVelocity v, ref TestHealth h,
                ref TestAgentContext a, ref TestTag t, ref TestBufferElement b) =>
            {
                p.X += 1;
                v.Dx += 1;
                h.Value += 1;
                a.AgentId += 1;
                t.Value += 1;
                b.Value += 1;
            });

        Assert.Equal(2f, world.GetComponent<TestPosition>(e).X);
        Assert.Equal(3f, world.GetComponent<TestVelocity>(e).Dx);
        Assert.Equal(4, world.GetComponent<TestHealth>(e).Value);
        Assert.Equal(5, world.GetComponent<TestAgentContext>(e).AgentId);
        Assert.Equal(6, world.GetComponent<TestTag>(e).Value);
        Assert.Equal(7, world.GetComponent<TestBufferElement>(e).Value);
    }
}
