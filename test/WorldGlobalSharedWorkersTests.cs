using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// GlobalSharedWorkers 模式回归：多个 World 共享进程级 worker 池执行并行作业，验证结果隔离、屏障等待与池随进程常驻。
/// </summary>
public sealed class WorldGlobalSharedWorkersTests
{
    private const int EntityCount = 5000;

    /// <summary>
    /// 共享屏障标记。
    /// </summary>
    private struct SharedBarrier
    {
    }

    /// <summary>
    /// X 加 1 的并行作业。
    /// </summary>
    private struct IncrementXJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            queryResult.ForEach<JobForEach<TestPosition>>((ref TestPosition p) => p.X += 1f);
        }
    }

    /// <summary>
    /// 提交作业的系统。
    /// </summary>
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
            updateContext.AddParallelSystem<IncrementXJob, SharedBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 依赖屏障的读取系统：作业完成后统计最小 X。
    /// </summary>
    private struct ReadAfterBarrierSystem : ISystem
    {
        public static float ObservedMinX;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            float min = float.MaxValue;
            foreach (var row in updateContext.Query<TestPosition>())
            {
                row.Deconstruct(out RefRW<TestPosition> p);
                min = MathF.Min(min, p.Value.X);
            }

            ObservedMinX = min;
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    [Fact]
    public void TwoSharedWorlds_JobsAndBarriers_ResultsStayIsolated()
    {
        using var worldA = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        worldA.AddDefaultFrameSystem<SubmitJobSystem>();
        worldA.AddDefaultFrameSystem<ReadAfterBarrierSystem, SharedBarrier>();
        worldA.InitializeSystems();
        worldA.StartSystems();
        for (int i = 0; i < EntityCount; i++)
            worldA.CreateEntity(new TestPosition { X = 1f });

        using var worldB = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        worldB.AddDefaultFrameSystem<SubmitJobSystem>();
        worldB.AddDefaultFrameSystem<ReadAfterBarrierSystem, SharedBarrier>();
        worldB.InitializeSystems();
        worldB.StartSystems();
        for (int i = 0; i < EntityCount; i++)
            worldB.CreateEntity(new TestPosition { X = 10f });

        worldA.Update(1f / 60f);
        Assert.Equal(2f, ReadAfterBarrierSystem.ObservedMinX);

        worldB.Update(1f / 60f);
        Assert.Equal(11f, ReadAfterBarrierSystem.ObservedMinX);

        // 再次更新 A：验证 A 的作业独立于 B 继续累加
        worldA.Update(1f / 60f);
        Assert.Equal(3f, ReadAfterBarrierSystem.ObservedMinX);

        worldA.StopSystems();
        worldA.DestroySystems();
        worldB.StopSystems();
        worldB.DestroySystems();
    }

    [Fact]
    public void SharedPool_SurvivesWorldDisposal()
    {
        var first = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        first.AddDefaultFrameSystem<SubmitJobSystem>();
        first.AddDefaultFrameSystem<ReadAfterBarrierSystem, SharedBarrier>();
        first.InitializeSystems();
        first.StartSystems();
        for (int i = 0; i < EntityCount; i++)
            first.CreateEntity(new TestPosition { X = 1f });

        first.Update(1f / 60f);
        Assert.Equal(2f, ReadAfterBarrierSystem.ObservedMinX);
        first.Dispose();

        // 前一个 World 销毁后，共享池仍为后续 World 服务
        using var second = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        second.AddDefaultFrameSystem<SubmitJobSystem>();
        second.AddDefaultFrameSystem<ReadAfterBarrierSystem, SharedBarrier>();
        second.InitializeSystems();
        second.StartSystems();
        second.CreateEntity(new TestPosition { X = 5f });

        second.Update(1f / 60f);
        Assert.Equal(6f, ReadAfterBarrierSystem.ObservedMinX);

        second.StopSystems();
        second.DestroySystems();
    }
}
