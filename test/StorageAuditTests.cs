using System.Runtime.CompilerServices;
using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;
using Xunit;

namespace ECSTest;

/// <summary>
/// 检查跨段迁移、缓存查询、关系索引和世界释放后的数据一致性。
/// </summary>
public sealed class StorageAuditTests
{
    /// <summary>
    /// 重复租用组件存储，验证默认值并记录强制回收后的进程占用。
    /// </summary>
    [Fact]
    public void ReuseDefaultValues()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var entities = new Entity[16384];
        for (int round = 1; round <= 30; round++)
        {
            using (var world = new World(WorldOptions.Lightweight))
            {
                world.CreateEntity(entities);
                foreach (var e in entities)
                {
                    world.AddComponent<TestPosition>(e);
                    Assert.Equal(default, world.GetComponent<TestPosition>(e));
                    world.SetComponent(e, new TestPosition { X = round, Y = -1 });
                }
                Assert.Equal(entities.Length, world.Query<TestPosition>().Count);
                world.DestroyEntity(entities.AsSpan());
                Assert.Equal(0, world.GetEntityCount());
            }
            if (round % 5 == 0)
            {
                long managed = GC.GetTotalMemory(true);
                process.Refresh();
                TestContext.Current.TestOutputHelper!.WriteLine($"round={round} managed={managed} private={process.PrivateMemorySize64}");
            }
        }
    }

    /// <summary>
    /// 记录世界局部句柄相同时的实际寻址范围。
    /// </summary>
    [Fact]
    public void WorldLocalIdentity()
    {
        using var a = new World(WorldOptions.Lightweight);
        using var b = new World(WorldOptions.Lightweight);
        var first = a.CreateEntity(new TestTag { Value = 1 });
        Assert.False(b.IsAlive(first));
        var second = b.CreateEntity(new TestTag { Value = 2 });
        Assert.Equal(first, second);
        b.SetComponent(first, new TestTag { Value = 3 });
        Assert.Equal(3, b.GetComponent<TestTag>(second).Value);
        Assert.Equal(1, a.GetComponent<TestTag>(first).Value);
    }

    /// <summary>
    /// 遍历期间记录替换命令，回放后检查每个载荷只出现一次。
    /// </summary>
    [Fact]
    public void DeferredReplacement()
    {
        using var world = new World(WorldOptions.Lightweight);
        var buffer = world.CommandBuffer;
        for (int i = 0; i < 4081; i++)
            world.CreateEntity(new TestTag { Value = i });
        var expected = new HashSet<int>();
        foreach (var row in world.Query<TestTag>())
        {
            int id = ((TestTag)row).Value;
            Assert.True(expected.Add(id));
            buffer.DestroyEntity((Entity)row);
            buffer.AddComponent(buffer.CreateEntity(), new TestHealth { Value = id });
        }
        Assert.Equal(4081, expected.Count);
        Assert.Equal(4081, world.Query<TestTag>().Count);
        Assert.False(world.Query<TestHealth>().Any());
        world.PlaybackRecordedCommands();
        Assert.False(world.Query<TestTag>().Any());
        Assert.Equal(4081, world.GetEntityCount());
        foreach (var row in world.Query<TestHealth>())
            Assert.True(expected.Remove(((TestHealth)row).Value));
        Assert.Empty(expected);
    }

    /// <summary>
    /// 多轮填满和清空实体段，按原始编号核对补位、迁移及托管引用。
    /// </summary>
    /// <param name="size">本轮实体数量。</param>
    [Theory]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(48)]
    [InlineData(2032)]
    [InlineData(2033)]
    [InlineData(4081)]
    [InlineData(32769)]
    public void RecycleSegments(int size)
    {
        using var world = new World(WorldOptions.Lightweight);
        var query = world.Query<TestPosition, TestEcsContext>();
        var entities = new Entity[size];
        var contexts = new TestEcsContext[size];
        for (int round = 0; round < 4; round++)
        {
            var stale = entities.ToArray();
            world.CreateEntity(entities);
            for (int i = 0; i < size; i++)
            {
                Assert.False(world.IsAlive(stale[i]));
                contexts[i] = new TestEcsContext { Id = i };
                world.AddComponent(entities[i], new TestPosition { X = i, Y = round });
                world.AddComponent(entities[i], contexts[i]);
                if (i % 2 == 0)
                    world.AddComponent(entities[i], new TestVelocity { Dx = i });
                if (i % 4 == 0)
                    world.RemoveComponent<TestVelocity>(entities[i]);
            }

            var live = entities.ToHashSet();
            foreach (int i in new[] { 0, size / 2, size - 1 })
            {
                world.DestroyEntity(entities[i]);
                Assert.True(live.Remove(entities[i]));
            }
            Assert.Equal(size - 3, query.Count);
            foreach (var row in query)
            {
                Entity e = row;
                Assert.True(live.Remove(e));
                RefRO<TestPosition> position = row;
                TestEcsContext context = row;
                int i = context.Id;
                Assert.Equal(entities[i], e);
                Assert.Same(contexts[i], context);
                Assert.Equal(i, position.Value.X);
                Assert.Equal(round, position.Value.Y);
                Assert.Equal(position.Value.X, world.GetComponent<TestPosition>(e).X);
                if (i % 4 == 2)
                    Assert.Equal(i, world.GetComponent<TestVelocity>(e).Dx);
            }
            Assert.Empty(live);
            world.DestroyEntity(entities.Where(e => world.IsAlive(e)).ToArray().AsSpan());
            Assert.False(query.Any());
            Assert.Equal(0, world.GetEntityCount());
        }
    }

    /// <summary>
    /// 对同一批数据逐列增加查询约束，核对八列值和实体映射。
    /// </summary>
    [Fact]
    public void QueryWidths()
    {
        using var world = new World(WorldOptions.Lightweight);
        var expected = new Dictionary<Entity, int>();
        for (int i = 0; i < 2111; i++)
        {
            var e = world.CreateEntity(new TestPosition { X = i }, new TestVelocity { Dx = i + 1 },
                new TestHealth { Value = i + 2 }, new TestTag { Value = i + 3 }, new TestAgentContext { AgentId = i + 4 });
            world.AddComponent(e, new TestBufferElement { Value = i + 5 });
            world.AddComponent(e, new TestSharedConfig { Seed = i + 6 });
            world.AddComponent(e, new TestEcsContext { Id = i + 7 });
            expected.Add(e, i);
        }
        Assert.Equal(expected.Count, world.Query<TestPosition>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity, TestHealth>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity, TestHealth, TestTag>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext, TestBufferElement>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext, TestBufferElement, TestSharedConfig>().Count);
        Assert.Equal(expected.Count, world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext, TestBufferElement, TestSharedConfig, TestEcsContext>().Count);
        foreach (var row in world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext, TestBufferElement, TestSharedConfig, TestEcsContext>())
        {
            Assert.True(expected.Remove(row, out int i));
            Assert.Equal(i + 0, ((TestPosition)row).X);
            Assert.Equal(i + 1, ((TestVelocity)row).Dx);
            Assert.Equal(i + 2, ((TestHealth)row).Value);
            Assert.Equal(i + 3, ((TestTag)row).Value);
            Assert.Equal(i + 4, ((TestAgentContext)row).AgentId);
            Assert.Equal(i + 5, ((TestBufferElement)row).Value);
            Assert.Equal(i + 6, ((TestSharedConfig)row).Seed);
            Assert.Equal(i + 7, ((TestEcsContext)row).Id);
        }
        Assert.Empty(expected);
    }

    /// <summary>
    /// 跨多个实体段验证不同查询宽度下末列的可写引用对齐。
    /// </summary>
    [Fact]
    public void IntermediateWidths()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entities = new Entity[2049];
        for (int i = 0; i < entities.Length; i++)
        {
            var e = world.CreateEntity(new TestPosition { X = i }, new TestVelocity(),
                new TestHealth(), new TestTag(), new TestAgentContext());
            world.AddComponent(e, new TestBufferElement());
            world.AddComponent(e, new TestSharedConfig());
            entities[i] = e;
        }
        foreach (var row in world.Query<TestPosition, TestVelocity, TestHealth>())
            ((RefRW<TestHealth>)row).Value.Value += (int)((TestPosition)row).X + 1;
        foreach (var row in world.Query<TestPosition, TestVelocity, TestHealth, TestTag>())
            ((RefRW<TestTag>)row).Value.Value += (int)((TestPosition)row).X + 1;
        foreach (var row in world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext>())
            ((RefRW<TestAgentContext>)row).Value.AgentId += (int)((TestPosition)row).X + 1;
        foreach (var row in world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext, TestBufferElement>())
            ((RefRW<TestBufferElement>)row).Value.Value += (int)((TestPosition)row).X + 1;
        foreach (var row in world.Query<TestPosition, TestVelocity, TestHealth, TestTag, TestAgentContext, TestBufferElement, TestSharedConfig>())
            ((RefRW<TestSharedConfig>)row).Value.Seed += (int)((TestPosition)row).X + 1;
        for (int i = 0; i < entities.Length; i++)
        {
            Assert.Equal(i + 1, world.GetComponent<TestHealth>(entities[i]).Value);
            Assert.Equal(i + 1, world.GetComponent<TestTag>(entities[i]).Value);
            Assert.Equal(i + 1, world.GetComponent<TestAgentContext>(entities[i]).AgentId);
            Assert.Equal(i + 1, world.GetComponent<TestBufferElement>(entities[i]).Value);
            Assert.Equal(i + 1, world.GetComponent<TestSharedConfig>(entities[i]).Seed);
        }
    }

    /// <summary>
    /// 一半子实体改挂后，分别验证解除关系和级联销毁。
    /// </summary>
    [Fact]
    public void SplitRelations()
    {
        using var world = new World(WorldOptions.Lightweight);
        var first = world.CreateEntity();
        var second = world.CreateEntity();
        var children = new Entity[4097];
        world.CreateEntity(children);
        for (int i = 0; i < children.Length; i++)
        {
            world.AddRelation<TestChildOf>(children[i], first);
            world.AddComponent(children[i], new TestTag { Value = i });
            if (i % 2 == 1)
                world.AddRelation<TestChildOf>(children[i], second);
        }
        world.DestroyEntity(first, cascade: false);
        for (int i = 0; i < children.Length; i++)
        {
            Assert.Equal(i, world.GetComponent<TestTag>(children[i]).Value);
            Assert.Equal(i % 2 == 1, world.TryGetRelationTarget<TestChildOf>(children[i], out var target));
            if (i % 2 == 1)
                Assert.Equal(second, target);
        }
        world.DestroyEntity(second, cascade: true);
        for (int i = 0; i < children.Length; i++)
            Assert.Equal(i % 2 == 0, world.IsAlive(children[i]));
    }

    /// <summary>
    /// 释放多轮世界后检查组件是否仍被池持有。
    /// </summary>
    [Fact]
    public void ReleasedReferences()
    {
        var refs = Enumerable.Range(0, 32).Select(_ => ReleaseWorld()).ToArray();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(refs, reference => Assert.False(reference.IsAlive));
    }

    /// <summary>
    /// 隔离局部变量并覆盖销毁、迁移和重复释放。
    /// </summary>
    /// <returns>托管组件的弱引用。</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ReleaseWorld()
    {
        using var world = new World(WorldOptions.Lightweight);
        var value = new TestEcsContext();
        var e = world.CreateEntity(value);
        world.AddComponent(e, new TestPosition());
        world.DestroyEntity(e);
        world.Dispose();
        return new WeakReference(value);
    }

#if DEBUG
    /// <summary>
    /// 检查段重新填充时的版本比较以及无关原型变化的隔离。
    /// </summary>
    /// <param name="job">是否使用作业分区。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefillDuringCallback(bool job)
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        var query = world.Query<TestPosition>();
        var rows = query.GetEnumerator();
        Assert.True(rows.MoveNext());
        world.CreateEntity(new TestVelocity());
        Assert.False(rows.MoveNext());
        var partition = new JobEntityQuery(world.QueryBuilder().WithAll<TestPosition>().Build().Core.GetArchetypeSegmentHead()!.Archetype);
        Entity replacement = default;
        int calls = 0;
        void Replace(ref TestPosition position)
        {
            calls++;
            position.X = 99;
            world.DestroyEntity(e);
            replacement = world.CreateEntity(new TestPosition { X = 42 });
        }
        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (job)
                partition.ForEach<TestPosition>(Replace);
            else
                query.Query<JobForEach<TestPosition>>(Replace);
        });
        Assert.Contains("遍历期间实体段", error.Message);
        Assert.Equal(1, calls);
        Assert.Equal(42f, world.GetComponent<TestPosition>(replacement).X);
    }
#endif
}
