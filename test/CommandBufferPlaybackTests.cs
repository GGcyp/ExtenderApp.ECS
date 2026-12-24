using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Entities;
using Xunit;

namespace ECSTest;

/// <summary>
/// 校验命令缓冲写入与主线程回放后实体状态一致。
/// </summary>
public sealed class CommandBufferPlaybackTests
{
    /// <summary>
    /// 验证销毁命令只在回放时销毁实体。
    /// </summary>
    [Fact]
    public void PlaybackRecordedCommands_DestroyEntity_Applies()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition());
        Assert.True(world.IsAlive(entity));

        world.CommandBuffer.DestroyEntity(entity);
        Assert.True(world.IsAlive(entity));

        world.PlaybackRecordedCommands();
        Assert.False(world.IsAlive(entity));
    }

    /// <summary>
    /// 验证旧批次的虚拟句柄不能修改或销毁任一批次的真实实体。
    /// </summary>
    [Fact]
    public void Playback_StaleVirtualEntity_DoesNotAffectLaterBatch()
    {
        using var world = new World();
        var buffer = world.CommandBuffer;
        var oldVirtual = buffer.CreateEntity();
        buffer.AddComponent(oldVirtual, new TestPosition { X = 1, Y = 2 });
        Assert.Equal(0, world.GetEntityCount());

        world.PlaybackRecordedCommands();
        Assert.Equal(1, world.GetEntityCount());

        var newVirtual = buffer.CreateEntity();
        Assert.NotEqual(oldVirtual, newVirtual);
        buffer.AddComponent(newVirtual, new TestPosition { X = 3, Y = 4 });
        buffer.AddComponent(oldVirtual, new TestVelocity { Dx = 9, Dy = 9 });
        buffer.SetComponent(oldVirtual, new TestPosition { X = 9, Y = 9 });
        buffer.DestroyEntity(oldVirtual);

        world.PlaybackRecordedCommands();

        Assert.Equal(2, world.GetEntityCount());
        Assert.Equal(2, world.Query<TestPosition>().Count);
        Assert.Equal(0, world.Query<TestVelocity>().Count);
        var foundFirst = false;
        var foundSecond = false;
        foreach (var entity in world.QueryBuilder().WithAll<TestPosition>().Build())
        {
            Assert.False(entity.IsVirtual);
            var position = world.GetComponent<TestPosition>(entity);
            if (position.X == 1f)
            {
                Assert.False(foundFirst);
                Assert.Equal(2f, position.Y);
                foundFirst = true;
            }
            else
            {
                Assert.False(foundSecond);
                Assert.Equal(3f, position.X);
                Assert.Equal(4f, position.Y);
                foundSecond = true;
            }
        }

        Assert.True(foundFirst);
        Assert.True(foundSecond);
    }

    /// <summary>
    /// 验证真实实体编号复用时旧版本的缓冲命令不会影响新实体。
    /// </summary>
    [Fact]
    public void Playback_StaleRealEntity_DoesNotAffectReusedId()
    {
        using var world = new World();
        var previous = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        var buffer = world.CommandBuffer;
        buffer.SetComponent(previous, new TestPosition { X = 9, Y = 9 });
        buffer.AddComponent(previous, new TestVelocity { Dx = 9, Dy = 9 });
        buffer.DestroyEntity(previous);

        world.DestroyEntity(previous);
        var replacement = world.CreateEntity(new TestPosition { X = 3, Y = 4 });
        Assert.Equal(previous.Id, replacement.Id);
        Assert.NotEqual(previous.Version, replacement.Version);

        world.PlaybackRecordedCommands();

        Assert.False(world.IsAlive(previous));
        Assert.True(world.IsAlive(replacement));
        Assert.Equal(1, world.GetEntityCount());
        Assert.Equal(0, world.Query<TestVelocity>().Count);
        var position = world.GetComponent<TestPosition>(replacement);
        Assert.Equal(3f, position.X);
        Assert.Equal(4f, position.Y);
    }

    /// <summary>
    /// 验证关系两端均为本批虚拟实体时回放能解析两端并建立正反查询结果。
    /// </summary>
    [Fact]
    public void Playback_AddRelation_BothVirtualEndpointsResolve()
    {
        using var world = new World();
        var buffer = world.CommandBuffer;
        var source = buffer.CreateEntity();
        var target = buffer.CreateEntity();
        buffer.AddComponent(source, new TestPosition { X = 1, Y = 2 });
        buffer.AddComponent(target, new TestVelocity { Dx = 3, Dy = 4 });
        buffer.AddRelation<TestChildOf>(source, target);
        Assert.Equal(0, world.GetEntityCount());

        world.PlaybackRecordedCommands();

        Assert.Equal(2, world.GetEntityCount());
        var sources = world.QueryBuilder().WithAll<TestPosition>().Build().GetEnumerator();
        Assert.True(sources.MoveNext());
        var realSource = sources.Current;
        Assert.False(sources.MoveNext());

        var targets = world.QueryBuilder().WithAll<TestVelocity>().Build().GetEnumerator();
        Assert.True(targets.MoveNext());
        var realTarget = targets.Current;
        Assert.False(targets.MoveNext());
        Assert.False(realSource.IsVirtual);
        Assert.False(realTarget.IsVirtual);

        Assert.True(world.TryGetRelationTarget<TestChildOf>(realSource, out var resolvedTarget));
        Assert.Equal(realTarget, resolvedTarget);

        var outgoing = world.GetOutgoingRelations(realSource);
        Assert.True(outgoing.MoveNext());
        Assert.Equal(RelationType.Create<TestChildOf>(), outgoing.Current.RelationType);
        Assert.Equal(realTarget, outgoing.Current.Target);
        Assert.False(outgoing.MoveNext());

        var incoming = world.GetIncomingRelations(realTarget);
        Assert.True(incoming.MoveNext());
        Assert.Equal(realSource, incoming.Current.Source);
        Assert.True(incoming.Current.Relations.On<TestChildOf>());
        Assert.False(incoming.MoveNext());
    }
}
