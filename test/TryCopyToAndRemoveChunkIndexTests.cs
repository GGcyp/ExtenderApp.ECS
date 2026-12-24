using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Components;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证原型跨段迁移、命令回放及随机结构修改后的实体和组件数据一致性。
/// </summary>
public sealed class TryCopyToAndRemoveChunkIndexTests
{
    /// <summary>
    /// 随机迁移压力测试的总步数。
    /// </summary>
    private const int StressIterationCount = 8000;

    /// <summary>
    /// 校验存活实体的原型行和非空组件列对应关系。
    /// </summary>
    /// <param name="world">实体所属世界。</param>
    /// <param name="entity">待校验的存活实体。</param>
    /// <param name="context">断言上下文。</param>
    /// <param name="chunkIndex">实体所在段下标。</param>
    /// <returns>实体所属原型。</returns>
    private static Archetype AssertEntityRow(World world, Entity entity, string context, out int chunkIndex)
    {
        Assert.True(world.IsAlive(entity), context);
        Assert.True(world.EManager.TryGetArchetype(entity, out var archetype, out int index), context);
        Assert.NotNull(archetype);
        Assert.True(archetype.Entities.TryFindLocalIndexForGlobalIndex(index, out int localIndex, out chunkIndex), context);
        Assert.Equal(entity, archetype.Entities[chunkIndex].Entities[localIndex]);

        foreach (var type in archetype.ComponentMask)
        {
            if (type.IsEmptyComponent)
                continue;

            Assert.True(archetype.ComponentMask.TryGetEncodedPosition(type, out int column), context);
            Assert.True(archetype.TryGetChunkList(column, out var chunks), context);
            Assert.NotNull(chunks);
            Assert.True(chunks.Count > chunkIndex,
                $"{context}: 段数={archetype.Entities.Count}，段下标={chunkIndex}，列 {column} ({type}) 块数={chunks.Count}。");
            Assert.Equal(archetype.Entities[chunkIndex].Count, chunks[chunkIndex].Count);
        }

        return archetype;
    }

    /// <summary>
    /// 验证跨段迁移和交换行位置更新后，源原型与目标原型中的数据保持一致。
    /// </summary>
    [Fact]
    public void AddComponent_SecondSegmentEntity_PreservesSwappedRowAndData()
    {
        using var world = new World();
        int firstSegmentCapacity = Settings.GetNextArchetypeChunkSize(0);
        var entities = new Entity[firstSegmentCapacity + 2];

        for (int i = 0; i < entities.Length; i++)
        {
            entities[i] = world.CreateEntity(
                new TestPosition { X = i, Y = -i },
                new TestVelocity { Dx = i + 1, Dy = i + 2 });
        }

        var moving = entities[firstSegmentCapacity];
        var source = AssertEntityRow(world, moving, "迁移前-源原型", out int sourceChunk);
        Assert.Equal(1, sourceChunk);
        Assert.Same(source, AssertEntityRow(world, entities[^1], "迁移前-待交换实体", out int swapChunk));
        Assert.Equal(1, swapChunk);

        world.AddComponent(moving, new TestHealth { Value = 42 });

        var target = AssertEntityRow(world, moving, "迁移后-目标原型", out _);
        Assert.NotSame(source, target);
        Assert.Equal(entities.Length - 1, source.EntityCount);
        Assert.Equal(1, target.EntityCount);
        Assert.Equal(entities.Length, world.GetEntityCount());
        Assert.Equal(42, world.GetComponent<TestHealth>(moving).Value);

        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            var actual = AssertEntityRow(world, entity, $"迁移后-实体 {i}", out _);
            Assert.Same(entity == moving ? target : source, actual);
            Assert.Equal(new TestPosition { X = i, Y = -i }, world.GetComponent<TestPosition>(entity));
            Assert.Equal(new TestVelocity { Dx = i + 1, Dy = i + 2 }, world.GetComponent<TestVelocity>(entity));
        }
    }

    /// <summary>
    /// 验证直接修改和命令回放迁移至已满首段的目标原型时，共有组件和其他实体不受影响。
    /// </summary>
    /// <param name="playback">是否通过命令缓冲回放执行迁移。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddComponent_TargetFirstSegmentFull_PreservesAllRows(bool playback)
    {
        using var world = new World();
        int firstSegmentCapacity = Settings.GetNextArchetypeChunkSize(0);
        var existing = new Entity[firstSegmentCapacity];

        for (int i = 0; i < existing.Length; i++)
        {
            existing[i] = world.CreateEntity(
                new TestPosition { X = i, Y = -i },
                new TestVelocity { Dx = i + 1, Dy = i + 2 },
                new TestTag { Value = i });
        }

        var target = AssertEntityRow(world, existing[^1], "迁移前-目标原型", out int lastChunk);
        Assert.Equal(0, lastChunk);
        Assert.Equal(firstSegmentCapacity, target.Entities[0].Count);

        var lone = world.CreateEntity(
            new TestPosition { X = 100, Y = 101 },
            new TestVelocity { Dx = 1, Dy = 2 });
        var source = AssertEntityRow(world, lone, "迁移前-源原型", out _);
        Assert.NotSame(source, target);

        if (playback)
        {
            world.CommandBuffer.AddComponent(lone, new TestTag { Value = 42 });
            world.PlaybackRecordedCommands();
        }
        else
        {
            world.AddComponent(lone, new TestTag { Value = 42 });
        }

        var actual = AssertEntityRow(world, lone, "迁移后-目标原型", out int targetChunk);
        Assert.Same(target, actual);
        Assert.Equal(1, targetChunk);
        Assert.Equal(0, source.EntityCount);
        Assert.Equal(existing.Length + 1, target.EntityCount);
        Assert.Equal(existing.Length + 1, world.GetEntityCount());
        Assert.Equal(new TestPosition { X = 100, Y = 101 }, world.GetComponent<TestPosition>(lone));
        Assert.Equal(new TestVelocity { Dx = 1, Dy = 2 }, world.GetComponent<TestVelocity>(lone));
        Assert.Equal(42, world.GetComponent<TestTag>(lone).Value);

        for (int i = 0; i < existing.Length; i++)
        {
            var entity = existing[i];
            Assert.Same(target, AssertEntityRow(world, entity, $"迁移后-已有实体 {i}", out int chunkIndex));
            Assert.Equal(0, chunkIndex);
            Assert.Equal(new TestPosition { X = i, Y = -i }, world.GetComponent<TestPosition>(entity));
            Assert.Equal(new TestVelocity { Dx = i + 1, Dy = i + 2 }, world.GetComponent<TestVelocity>(entity));
            Assert.Equal(i, world.GetComponent<TestTag>(entity).Value);
        }
    }

    /// <summary>
    /// 验证固定随机序列中的创建、迁移、回放、删除均保持实体行、组件列和组件数据一致。
    /// </summary>
    [Fact]
    public void Stress_RandomMigrations_VerifyChunkListCoversEntitySegmentIndex_OrThrow()
    {
        var rng = new Random(20260412);
        using var world = new World();
        var entities = new List<(Entity Entity, TestPosition Position, int? Tag)>();

        for (int step = 0; step < StressIterationCount; step++)
        {
            int roll = rng.Next(100);
            if (roll < 40 || entities.Count == 0)
            {
                var position = new TestPosition { X = step, Y = roll };
                var entity = world.CreateEntity(position, new TestVelocity { Dx = 1, Dy = 1 });
                entities.Add((entity, position, null));
            }
            else
            {
                int selected = rng.Next(entities.Count);
                var expected = entities[selected];
                if (roll < 70)
                {
                    if (rng.Next(2) == 0)
                        world.CommandBuffer.AddComponent(expected.Entity, new TestTag { Value = step });
                    else
                        world.AddComponent(expected.Entity, new TestTag { Value = step });

                    world.PlaybackRecordedCommands();
                    expected.Tag = step;
                    entities[selected] = expected;
                }
                else if (roll < 85)
                {
                    world.RemoveComponent<TestTag>(expected.Entity);
                    expected.Tag = null;
                    entities[selected] = expected;
                }
                else
                {
                    world.DestroyEntity(expected.Entity);
                    Assert.False(world.IsAlive(expected.Entity));
                    entities.RemoveAt(selected);
                }
            }

            Assert.Equal(entities.Count, world.GetEntityCount());
            foreach (var expected in entities)
            {
                var entity = expected.Entity;
                var archetype = AssertEntityRow(world, entity, $"step={step}, entity={entity}", out _);
                Assert.Equal(expected.Position, world.GetComponent<TestPosition>(entity));
                Assert.Equal(new TestVelocity { Dx = 1, Dy = 1 }, world.GetComponent<TestVelocity>(entity));
                Assert.Equal(expected.Tag.HasValue, archetype.ComponentMask.On(ComponentType.Create<TestTag>()));
                if (expected.Tag.HasValue)
                    Assert.Equal(expected.Tag.Value, world.GetComponent<TestTag>(entity).Value);
            }
        }
    }
}
