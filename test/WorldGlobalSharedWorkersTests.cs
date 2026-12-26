using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// GlobalSharedWorkers 模式回归：多个 World 共享进程级 worker 池执行并行作业，验证结果隔离、作业等待与池随进程常驻。
/// </summary>
public sealed class WorldGlobalSharedWorkersTests
{
    private const int EntityCount = 5000;

    /// <summary>
    /// 用于确认两个世界的作业在同一时段处于运行状态的信号。
    /// </summary>
    private static CountdownEvent? overlapGate;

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

        /// <summary>
        /// 向本世界提交横坐标更新作业。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<IncrementXJob>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 依赖作业的读取系统：作业完成后统计最小 X。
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

    /// <summary>
    /// 两个世界交替更新时，按类型等待的作业结果仅属于当前世界。
    /// </summary>
    [Fact]
    public void TwoSharedWorlds_JobsAndBarriers_ResultsStayIsolated()
    {
        using var worldA = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        worldA.AddDefaultFrameSystem<SubmitJobSystem>();
        worldA.AddDefaultFrameSystem<ReadAfterBarrierSystem>().DependsOn<IncrementXJob>();
        worldA.InitializeSystems();
        worldA.StartSystems();
        for (int i = 0; i < EntityCount; i++)
            worldA.CreateEntity(new TestPosition { X = 1f });

        using var worldB = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        worldB.AddDefaultFrameSystem<SubmitJobSystem>();
        worldB.AddDefaultFrameSystem<ReadAfterBarrierSystem>().DependsOn<IncrementXJob>();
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

    /// <summary>
    /// 保存当前世界等待作业后应观察到的实体数据。
    /// </summary>
    /// <param name="Target">读取目标实体。</param>
    /// <param name="X">预期位置 X。</param>
    private readonly record struct ExpectedPosition(Entity Target, float X);

    /// <summary>
    /// 等待两个世界的作业均启动后再更新本世界实体。
    /// </summary>
    private struct OverlappingJob : IParallelSystem
    {
        /// <summary>
        /// 确认两个作业实际交叠的信号。
        /// </summary>
        private readonly CountdownEvent _gate;

        /// <summary>
        /// 绑定跨世界作业同步信号。
        /// </summary>
        /// <param name="gate">确认两个作业均已启动的信号。</param>
        public OverlappingJob(CountdownEvent gate) => _gate = gate;

        /// <summary>
        /// 确认另一世界作业已启动，然后更新本世界的位置。
        /// </summary>
        /// <param name="queryResult">本世界实体查询结果。</param>
        /// <param name="updateContext">本世界作业更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            _gate.Signal();
            if (!_gate.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("两个世界的作业未能同时启动。");

            queryResult.ForEach((ref TestPosition position) => position.X += 1f);
        }
    }

    /// <summary>
    /// 提交跨世界并发运行的作业。
    /// </summary>
    private struct SubmitOverlappingJobSystem : ISystem
    {
        /// <summary>
        /// 无需初始化操作。
        /// </summary>
        /// <param name="createContext">系统创建上下文。</param>
        public void OnCreate(ref SystemCreateContext createContext) { }

        /// <summary>
        /// 无需启动操作。
        /// </summary>
        public void OnStart() { }

        /// <summary>
        /// 提交当前世界的异步作业。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<OverlappingJob>(new OverlappingJob(overlapGate!));

        /// <summary>
        /// 无需停止操作。
        /// </summary>
        public void OnStop() { }

        /// <summary>
        /// 无需销毁操作。
        /// </summary>
        public void OnDestroy() { }
    }

    /// <summary>
    /// 在本世界的作业完成后验证组件值。
    /// </summary>
    private struct ReadOverlappingJobSystem : ISystem
    {
        /// <summary>
        /// 无需初始化操作。
        /// </summary>
        /// <param name="createContext">系统创建上下文。</param>
        public void OnCreate(ref SystemCreateContext createContext) { }

        /// <summary>
        /// 无需启动操作。
        /// </summary>
        public void OnStart() { }

        /// <summary>
        /// 验证本世界当前实体的数据。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            var expected = updateContext.GetWorldComponent<ExpectedPosition>();
            Assert.Equal(expected.X, updateContext.GetComponent<TestPosition>(expected.Target).X);
        }

        /// <summary>
        /// 无需停止操作。
        /// </summary>
        public void OnStop() { }

        /// <summary>
        /// 无需销毁操作。
        /// </summary>
        public void OnDestroy() { }
    }

    /// <summary>
    /// 在调用线程上独立创建并更新使用共享线程池的世界。
    /// </summary>
    /// <param name="initialX">实体初始位置 X。</param>
    /// <returns>作业完成后的实体位置 X。</returns>
    private static float RunOverlappingWorld(float initialX)
    {
        using var world = new World(new WorldOptions
        {
            ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers,
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
            JobTimeoutMs = 15000,
        });

        var entity = world.CreateEntity(new TestPosition { X = initialX });
        world.SetWorldComponent(new ExpectedPosition(entity, initialX + 1f));
        world.AddDefaultFrameSystem<SubmitOverlappingJobSystem>();
        world.AddDefaultFrameSystem<ReadOverlappingJobSystem>().DependsOn<OverlappingJob>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        float result = world.GetComponent<TestPosition>(entity).X;
        world.StopSystems();
        world.DestroySystems();
        return result;
    }

    /// <summary>
    /// 验证两个世界并发提交同类型作业时，各自的数据和等待结果保持隔离。
    /// </summary>
    [Fact]
    public async Task SharedPool_OverlappingWorldJobs_StayIsolated()
    {
        using var gate = new CountdownEvent(2);
        overlapGate = gate;

        try
        {
            var first = Task.Factory.StartNew(() => RunOverlappingWorld(1f),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var second = Task.Factory.StartNew(() => RunOverlappingWorld(10f),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            float[] results = await Task.WhenAll(first, second);
            Assert.Equal(new[] { 2f, 11f }, results);
        }
        finally
        {
            overlapGate = null;
        }
    }

    /// <summary>
    /// 验证第一个世界释放后第二个世界仍能通过共享线程池完成依赖。
    /// </summary>
    [Fact]
    public void SharedPool_SurvivesWorldDisposal()
    {
        var first = new World(new WorldOptions { ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers });
        first.AddDefaultFrameSystem<SubmitJobSystem>();
        first.AddDefaultFrameSystem<ReadAfterBarrierSystem>().DependsOn<IncrementXJob>();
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
        second.AddDefaultFrameSystem<ReadAfterBarrierSystem>().DependsOn<IncrementXJob>();
        second.InitializeSystems();
        second.StartSystems();
        second.CreateEntity(new TestPosition { X = 5f });

        second.Update(1f / 60f);
        Assert.Equal(6f, ReadAfterBarrierSystem.ObservedMinX);

        second.StopSystems();
        second.DestroySystems();
    }
}
