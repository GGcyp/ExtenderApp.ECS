using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using Xunit;

namespace ECSTest;

/// <summary>
/// <see cref="ExtenderApp.ECS.Commands.EntityCommandReader" /> 回放相关测试：虚拟和真实实体的顺序及并行写入。
/// </summary>
public sealed class EntityCommandReaderMultithreadedTests
{
    /// <summary>
    /// 并行记录命令的工作项数量。
    /// </summary>
    private const int ThreadCount = 8;

    /// <summary>
    /// 每个工作项写入的实体数量。
    /// </summary>
    private const int IterationsPerThread = 128;

    /// <summary>
    /// 验证单线程记录虚拟实体及两个组件的命令能够完整回放。
    /// </summary>
    [Fact]
    public void Playback_VirtualEntity_TwoAddsSequential_Baseline()
    {
        using var world = new World();
        var buffer = world.CommandBuffer;
        const int count = 80;
        for (int i = 0; i < count; i++)
        {
            var entity = buffer.CreateEntity();
            buffer.AddComponent(entity, new TestPosition { X = i, Y = -1 });
            buffer.AddComponent(entity, new TestVelocity { Dx = 7, Dy = 8 });
        }

        Assert.Equal(0, world.GetEntityCount());
        world.PlaybackRecordedCommands();

        Assert.Equal(count, world.GetEntityCount());
        Assert.Equal(count, world.Query<TestPosition, TestVelocity>().Count);

        var slots = new bool[count];
        foreach (EntityQueryRow<TestPosition, TestVelocity> row in world.Query<TestPosition, TestVelocity>())
        {
            row.Deconstruct(out RefRW<TestPosition> position, out RefRW<TestVelocity> velocity);
            int slot = (int)position.Value.X;
            Assert.InRange(slot, 0, count - 1);
            Assert.Equal((float)slot, position.Value.X);
            Assert.False(slots[slot]);
            slots[slot] = true;
            Assert.Equal(-1f, position.Value.Y);
            Assert.Equal(7f, velocity.Value.Dx);
            Assert.Equal(8f, velocity.Value.Dy);
        }

        Assert.All(slots, slot => Assert.True(slot));
    }

    /// <summary>
    /// 验证真实实体的多条组件命令按顺序回放，并在原型迁移中保留其他数据。
    /// </summary>
    [Fact]
    public void Playback_RealEntity_BufferAddVelocitySequential_Baseline()
    {
        using var world = new World();
        var buffer = world.CommandBuffer;
        const int count = 100;
        var entities = new Entity[count];
        for (int i = 0; i < count; i++)
        {
            entities[i] = world.CreateEntity(new TestPosition { X = i, Y = i });
            world.AddComponent(entities[i], new TestEcsContext { Name = $"Entity_{i}", Id = i });
            world.AddComponent(entities[i], new TestAgentContext { AgentId = i });
            world.AddComponent(entities[i], new TestBufferElement { Value = i });
            world.AddComponent(entities[i], new TestTag { Value = i });
        }

        for (int i = 0; i < count; i++)
        {
            buffer.AddComponent(entities[i], new TestVelocity { Dx = i, Dy = -i });
            buffer.RemoveComponent<TestPosition>(entities[i]);
            buffer.SetComponent(entities[i], new TestAgentContext { AgentId = i * 2 });
        }

        Assert.Equal(count, world.Query<TestPosition>().Count);
        Assert.Equal(0, world.Query<TestVelocity>().Count);
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(i, world.GetComponent<TestAgentContext>(entities[i]).AgentId);
        }

        world.PlaybackRecordedCommands();

        Assert.Equal(count, world.GetEntityCount());
        Assert.Equal(0, world.Query<TestPosition>().Count);
        Assert.Equal(count, world.Query<TestVelocity>().Count);
        for (int i = 0; i < count; i++)
        {
            var velocity = world.GetComponent<TestVelocity>(entities[i]);
            Assert.Equal(i, velocity.Dx);
            Assert.Equal(-i, velocity.Dy);
            var context = world.GetComponent<TestEcsContext>(entities[i]);
            Assert.Equal($"Entity_{i}", context.Name);
            Assert.Equal(i, context.Id);
            var agent = world.GetComponent<TestAgentContext>(entities[i]);
            Assert.Equal(i * 2, agent.AgentId);
            Assert.Equal(i, world.GetComponent<TestBufferElement>(entities[i]).Value);
            Assert.Equal(i, world.GetComponent<TestTag>(entities[i]).Value);
        }
    }

    /// <summary>
    /// 验证并行无锁记录的虚拟实体和组件载荷回放后无遗漏、重复或错配。
    /// </summary>
    [Fact]
    public void Playback_VirtualEntity_ParallelWriters_SlotsAndPayloadsConsistent()
    {
        using var world = new World();
        var buffer = world.CommandBuffer;
        int total = ThreadCount * IterationsPerThread;

        Parallel.For(0, ThreadCount, worker =>
        {
            for (int i = 0; i < IterationsPerThread; i++)
            {
                int slot = worker * IterationsPerThread + i;
                var entity = buffer.CreateEntity();
                buffer.AddComponent(entity, new TestPosition { X = slot, Y = worker });
                buffer.AddComponent(entity, new TestVelocity { Dx = worker, Dy = i });
            }
        });

        Assert.Equal(0, world.GetEntityCount());
        world.PlaybackRecordedCommands();

        Assert.Equal(total, world.GetEntityCount());
        Assert.Equal(total, world.Query<TestPosition, TestVelocity>().Count);

        var slotHits = new int[total];
        var entities = new HashSet<Entity>();
        foreach (EntityQueryRow<TestPosition, TestVelocity> row in world.Query<TestPosition, TestVelocity>())
        {
            row.Deconstruct(out RefRW<TestPosition> position, out RefRW<TestVelocity> velocity, out Entity entity);
            Assert.False(entity.IsVirtual);
            Assert.True(entities.Add(entity), "查询结果中出现重复实体行。");

            int slot = (int)position.Value.X;
            Assert.InRange(slot, 0, total - 1);
            Assert.Equal((float)slot, position.Value.X);
            int worker = slot / IterationsPerThread;
            int iteration = slot % IterationsPerThread;
            Assert.Equal((float)worker, position.Value.Y);
            Assert.Equal((float)worker, velocity.Value.Dx);
            Assert.Equal((float)iteration, velocity.Value.Dy);
            slotHits[slot]++;
        }

        Assert.Equal(total, entities.Count);
        Assert.All(slotHits, hits => Assert.Equal(1, hits));
    }

    /// <summary>
    /// 验证并行添加组件命令回放后每个真实实体的组件值与自身下标一致。
    /// </summary>
    [Fact]
    public void Playback_RealEntity_ParallelBufferAdds_MatchesPerEntityPayload()
    {
        using var world = new World();
        var buffer = world.CommandBuffer;
        int count = ThreadCount * IterationsPerThread;
        var entities = new Entity[count];
        for (int i = 0; i < count; i++)
            entities[i] = world.CreateEntity(new TestPosition { X = i, Y = 0 });

        Parallel.For(0, count, i =>
            buffer.AddComponent(entities[i], new TestVelocity { Dx = i, Dy = i * 2 }));

        Assert.Equal(0, world.Query<TestVelocity>().Count);
        world.PlaybackRecordedCommands();

        Assert.Equal(count, world.GetEntityCount());
        Assert.Equal(count, world.Query<TestPosition, TestVelocity>().Count);
        for (int i = 0; i < count; i++)
        {
            var position = world.GetComponent<TestPosition>(entities[i]);
            Assert.Equal((float)i, position.X);
            Assert.Equal(0f, position.Y);
            var velocity = world.GetComponent<TestVelocity>(entities[i]);
            Assert.Equal((float)i, velocity.Dx);
            Assert.Equal(i * 2f, velocity.Dy);
        }
    }
}
