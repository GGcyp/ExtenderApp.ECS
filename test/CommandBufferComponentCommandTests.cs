using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 命令缓冲中的组件类命令经 <see cref="World.PlaybackRecordedCommands"/> 回放后的行为。
/// </summary>
public sealed class CommandBufferComponentCommandTests
{
    /// <summary>
    /// 验证带载荷的添加命令仅在回放后添加组件并写入值。
    /// </summary>
    [Fact]
    public void Playback_AddComponentWithData_AddsArchetypeColumn()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        Assert.Equal(1, world.Query<TestPosition>().Count);

        world.CommandBuffer.AddComponent(entity, new TestVelocity { Dx = 3, Dy = 4 });
        Assert.Equal(0, world.Query<TestPosition, TestVelocity>().Count);

        world.PlaybackRecordedCommands();

        Assert.Equal(1, world.Query<TestPosition, TestVelocity>().Count);
        var velocity = world.GetComponent<TestVelocity>(entity);
        Assert.Equal(3f, velocity.Dx);
        Assert.Equal(4f, velocity.Dy);
        var position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(1f, position.X);
        Assert.Equal(2f, position.Y);
    }

    /// <summary>
    /// 验证设置已有组件的命令在回放前保留旧值、回放后写入新值。
    /// </summary>
    [Fact]
    public void Playback_SetComponent_OverwritesExistingColumn()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        world.CommandBuffer.SetComponent(entity, new TestPosition { X = 9, Y = 8 });

        var oldPosition = world.GetComponent<TestPosition>(entity);
        Assert.Equal(1f, oldPosition.X);
        Assert.Equal(2f, oldPosition.Y);

        world.PlaybackRecordedCommands();

        var position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(9f, position.X);
        Assert.Equal(8f, position.Y);
    }

    /// <summary>
    /// 验证设置缺失组件时回放会添加组件并保留原有组件值。
    /// </summary>
    [Fact]
    public void Playback_SetComponent_WhenMigratingArchetype_WritesNewColumn()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        world.CommandBuffer.SetComponent(entity, new TestVelocity { Dx = 5, Dy = 6 });
        Assert.Equal(0, world.Query<TestPosition, TestVelocity>().Count);

        world.PlaybackRecordedCommands();

        Assert.Equal(1, world.Query<TestPosition, TestVelocity>().Count);
        var velocity = world.GetComponent<TestVelocity>(entity);
        Assert.Equal(5f, velocity.Dx);
        Assert.Equal(6f, velocity.Dy);
        var position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(1f, position.X);
        Assert.Equal(2f, position.Y);
    }

    /// <summary>
    /// 验证移除最后一个组件不会销毁实体。
    /// </summary>
    [Fact]
    public void Playback_RemoveComponent_WhenResultingMaskEmpty_StripsEntityFromQuery()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 1 });

        world.CommandBuffer.RemoveComponent<TestPosition>(entity);
        Assert.Equal(1, world.Query<TestPosition>().Count);

        world.PlaybackRecordedCommands();

        Assert.Equal(0, world.Query<TestPosition>().Count);
        Assert.True(world.IsAlive(entity));
        Assert.Equal(1, world.GetEntityCount());
    }

    /// <summary>
    /// 验证移除部分组件时保留其他组件及其原值。
    /// </summary>
    [Fact]
    public void Playback_RemoveComponent_FromTwoComponentEntity_LeavesRemainingColumn()
    {
        using var world = new World();
        var entity = world.CreateEntity(
            new TestPosition { X = 1, Y = 2 },
            new TestVelocity { Dx = 1, Dy = 0 });

        world.CommandBuffer.RemoveComponent<TestVelocity>(entity);
        Assert.Equal(1, world.Query<TestPosition, TestVelocity>().Count);

        world.PlaybackRecordedCommands();

        Assert.Equal(0, world.Query<TestVelocity>().Count);
        Assert.Equal(1, world.Query<TestPosition>().Count);
        var position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(1f, position.X);
        Assert.Equal(2f, position.Y);
    }

    /// <summary>
    /// 验证无载荷添加缺失组件会使用默认值。
    /// </summary>
    [Fact]
    public void Playback_AddComponentWithoutPayload_UsesDefaultStruct()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition());
        world.CommandBuffer.AddComponent<TestVelocity>(entity);
        Assert.Equal(0, world.Query<TestVelocity>().Count);

        world.PlaybackRecordedCommands();

        var velocity = world.GetComponent<TestVelocity>(entity);
        Assert.Equal(0f, velocity.Dx);
        Assert.Equal(0f, velocity.Dy);
    }

    /// <summary>
    /// 验证无载荷添加已有组件保留原值，而带载荷添加会覆盖原值。
    /// </summary>
    [Fact]
    public void Playback_AddExistingComponent_RespectsPayload()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        world.CommandBuffer.AddComponent<TestPosition>(entity);

        world.PlaybackRecordedCommands();

        var position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(1f, position.X);
        Assert.Equal(2f, position.Y);

        world.CommandBuffer.AddComponent(entity, new TestPosition { X = 3, Y = 4 });
        position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(1f, position.X);
        Assert.Equal(2f, position.Y);

        world.PlaybackRecordedCommands();

        position = world.GetComponent<TestPosition>(entity);
        Assert.Equal(3f, position.X);
        Assert.Equal(4f, position.Y);
        Assert.Equal(1, world.Query<TestPosition>().Count);
    }
}
