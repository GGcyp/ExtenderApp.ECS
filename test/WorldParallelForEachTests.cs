using System.Threading;
using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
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

    /// <summary>
    /// 通过实体标识校验组件对应关系并更新位置和速度。
    /// </summary>
    private struct TwoComponentJob : IParallelSystem
    {
        public static int EntityRuns;

        /// <summary>
        /// 验证实体对应的组件并写入更新数据。
        /// </summary>
        /// <param name="queryResult">待处理的实体查询结果。</param>
        /// <param name="updateContext">作业更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            queryResult.ForEach<TwoComponentWithEntityJob>((Entity entity, ref TestPosition position, ref TestVelocity velocity) =>
            {
                Assert.Equal(2f * entity.Id, position.X);
                Assert.Equal(entity.Id + 2f, velocity.Dx);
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

    /// <summary>
    /// 验证并行遍历准确且仅更新每个实体一次。
    /// </summary>
    [Fact]
    public void ParallelForEach_TwoComponentsWithEntity_UpdatesAllEntities()
    {
        TwoComponentJob.EntityRuns = 0;
        using var world = new World();
        world.AddDefaultFrameSystem<SubmitJobSystem>();
        world.InitializeSystems();
        world.StartSystems();

        var entities = new Entity[EntityCount];
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = world.CreateEntity(new TestPosition(), new TestVelocity());
            entities[i] = entity;
            world.SetComponent(entity, new TestPosition { X = 2f * entity.Id, Y = -entity.Id });
            world.SetComponent(entity, new TestVelocity { Dx = entity.Id + 2f, Dy = -entity.Id });
        }

        world.Update(1f / 60f);

        Assert.Equal(EntityCount, TwoComponentJob.EntityRuns);
        Assert.Equal(EntityCount, world.GetEntityCount());

        for (int i = 0; i < entities.Length; i++)
        {
            var position = world.GetComponent<TestPosition>(entities[i]);
            var velocity = world.GetComponent<TestVelocity>(entities[i]);
            int id = entities[i].Id;
            Assert.Equal(3f * id + 2f, position.X);
            Assert.Equal(1f - id, position.Y);
            Assert.Equal(id + 3f, velocity.Dx);
            Assert.Equal(-(float)id, velocity.Dy);
        }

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
