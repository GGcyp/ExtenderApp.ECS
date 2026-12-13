using System.Threading;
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
/// 并行系统委托遍历回归测试：覆盖多组件行、实体参数与按引用写回。
/// </summary>
public sealed class WorldParallelForEachTests
{
    private const int EntityCount = 20000;

    /// <summary>空组件（tag）。</summary>
    private struct EmptyTag
    {
    }

    /// <summary>混合实体与组件参数的委托（泛型 ForEach 无法从 lambda 推断，需显式委托类型）。</summary>
    private delegate void TwoComponentWithEntityJob(Entity entity, ref TestPosition position, ref TestVelocity velocity);

    /// <summary>双组件系统：X 加速度、Y 加 1、速度加 1；实体参数用于计数。</summary>
    private struct TwoComponentJob : IParallelSystem
    {
        public static int EntityRuns;

        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            queryResult.ForEach<TwoComponentWithEntityJob>((Entity entity, ref TestPosition position, ref TestVelocity velocity) =>
            {
                position.X += velocity.Dx;
                position.Y += 1f;
                velocity.Dx += 1f;
                Interlocked.Increment(ref EntityRuns);
            });
        }
    }

    /// <summary>每帧提交双组件作业。</summary>
    private struct SubmitJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<TwoComponentJob>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    [Fact]
    public void ParallelForEach_TwoComponentsWithEntity_UpdatesAllEntities()
    {
        TwoComponentJob.EntityRuns = 0;
        using var world = new World();
        world.AddDefaultFrameSystem<SubmitJobSystem>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 0f }, new TestVelocity { Dx = 2f, Dy = 0f });

        world.Update(1f / 60f);

        Assert.Equal(EntityCount, TwoComponentJob.EntityRuns);

        // 主线程校验全部实体结果
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxSpeed = float.MinValue;
        foreach (var row in world.Query<TestPosition, TestVelocity>())
        {
            row.Deconstruct(out RefRW<TestPosition> position, out RefRW<TestVelocity> velocity);
            minX = MathF.Min(minX, position.Value.X);
            minY = MathF.Min(minY, position.Value.Y);
            maxSpeed = MathF.Max(maxSpeed, velocity.Value.Dx);
        }

        Assert.Equal(3f, minX);
        Assert.Equal(1f, minY);
        Assert.Equal(3f, maxSpeed);

        world.StopSystems();
        world.DestroySystems();
    }

    [Fact]
    public void TagComponent_DoesNotBreakColumnAlignment()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1f }, new TestVelocity());
        world.AddComponent<EmptyTag>(entity);

        Assert.True(world.EManager.TryGetArchetype(entity, out var archetype, out _));
        Assert.True(ParallelSystemsExpansion.AreAllColumnsAligned(archetype!));
    }
}
