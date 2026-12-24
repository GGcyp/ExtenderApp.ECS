using System.Threading;
using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// 作业屏障（前置依赖）测试：声明依赖屏障的主线程系统，在其运行前框架会等待该屏障上的并行作业全部完成。
/// 显式启用异步提交，验证指定屏障完成后方可读取作业结果，以及无关屏障不阻塞消费者。
/// </summary>
public sealed class WorldSystemBarrierTests
{
    /// <summary>屏障标记类型（空结构体，仅作编译期标识）。</summary>
    private struct PhysicsBarrier
    {
    }

    /// <summary>
    /// 常规屏障测试的实体数量，覆盖多个原型分块。
    /// </summary>
    private const int EntityCount = 5000;

    /// <summary>
    /// 快屏障消费者用于释放慢作业的信号。
    /// </summary>
    private static ManualResetEventSlim? releaseSlowJob;

    /// <summary>第二个屏障标记类型。</summary>
    private struct AudioBarrier
    {
    }

    /// <summary>从未提交作业的屏障标记类型（用于验证空屏障静默跳过）。</summary>
    private struct UnusedBarrier
    {
    }

    /// <summary>链式依赖第 1 级屏障。</summary>
    private struct StageOneBarrier
    {
    }

    /// <summary>链式依赖第 2 级屏障。</summary>
    private struct StageTwoBarrier
    {
    }

    /// <summary>链式依赖第 3 级屏障。</summary>
    private struct StageThreeBarrier
    {
    }

    /// <summary>链式依赖第 4 级屏障。</summary>
    private struct StageFourBarrier
    {
    }

    /// <summary>
    /// 无关的慢作业屏障。
    /// </summary>
    private struct SlowBarrier
    {
    }

    /// <summary>
    /// 消费者依赖的快作业屏障。
    /// </summary>
    private struct FastBarrier
    {
    }

    /// <summary>并行作业：把每个实体的 TestPosition.X 加 1；休眠放大竞态窗口。</summary>
    private struct IncrementXJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            queryResult.ForEach((ref TestPosition position) => position.X += 1f);
        }
    }

    /// <summary>并行作业：把每个实体的 TestPosition.Y 加 1。</summary>
    private struct IncrementYJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            queryResult.ForEach((ref TestPosition position) => position.Y += 1f);
        }
    }

    /// <summary>提交系统：每帧把并行作业挂到 PhysicsBarrier。</summary>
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
            updateContext.AddParallelSystem<IncrementXJob, PhysicsBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>提交系统：每帧把两个并行作业分别挂到 PhysicsBarrier 与 AudioBarrier。</summary>
    private struct SubmitTwoJobsSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<IncrementXJob, PhysicsBarrier>();
            updateContext.AddParallelSystem<IncrementYJob, AudioBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>读取系统：记录本帧观察到的 X/Y 最小值（若屏障等待生效，作业必然已完成）。</summary>
    private struct ReadAfterJobSystem : ISystem
    {
        public static int Runs;
        public static int ObservedMinX;
        public static int ObservedMinY;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            float minX = float.MaxValue;
            float minY = float.MaxValue;
            foreach (var row in updateContext.Query<TestPosition>())
            {
                row.Deconstruct(out RefRW<TestPosition> position);
                minX = MathF.Min(minX, position.Value.X);
                minY = MathF.Min(minY, position.Value.Y);
            }

            ObservedMinX = (int)minX;
            ObservedMinY = (int)minY;
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 链式依赖辅助：查询所有实体并返回当前 X/Y 的最小值。
    /// </summary>
    private static (int MinX, int MinY) QueryMinXY(ref SystemUpdateContext updateContext)
    {
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        foreach (var row in updateContext.Query<TestPosition>())
        {
            row.Deconstruct(out RefRW<TestPosition> position);
            minX = MathF.Min(minX, position.Value.X);
            minY = MathF.Min(minY, position.Value.Y);
        }

        return ((int)minX, (int)minY);
    }

    /// <summary>链式第 1 个系统：提交 X+1 作业到 StageOneBarrier。</summary>
    private struct SubmitFirstJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<IncrementXJob, StageOneBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>链式第 2 个系统：依赖 StageOneBarrier；观察 X 后提交 X+1 作业到 StageTwoBarrier。</summary>
    private struct MiddleOneSystem : ISystem
    {
        public static int Runs;
        public static int ObservedMinX;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            ObservedMinX = QueryMinXY(ref updateContext).MinX;
            updateContext.AddParallelSystem<IncrementXJob, StageTwoBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>链式第 3 个系统：依赖 StageTwoBarrier；观察 X 后提交 Y+1 作业到 StageThreeBarrier。</summary>
    private struct MiddleTwoSystem : ISystem
    {
        public static int Runs;
        public static int ObservedMinX;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            ObservedMinX = QueryMinXY(ref updateContext).MinX;
            updateContext.AddParallelSystem<IncrementYJob, StageThreeBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>链式第 4 个系统：依赖 StageThreeBarrier；观察 Y 后提交 Y+1 作业到 StageFourBarrier。</summary>
    private struct MiddleThreeSystem : ISystem
    {
        public static int Runs;
        public static int ObservedMinY;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            ObservedMinY = QueryMinXY(ref updateContext).MinY;
            updateContext.AddParallelSystem<IncrementYJob, StageFourBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>链式第 5 个系统（最终读取）：依赖 StageFourBarrier；观察最终的 X、Y。</summary>
    private struct FinalChainReadSystem : ISystem
    {
        public static int Runs;
        public static int ObservedMinX;
        public static int ObservedMinY;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            (ObservedMinX, ObservedMinY) = QueryMinXY(ref updateContext);
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 等待快屏障消费者释放后才完成的慢作业。
    /// </summary>
    private struct SlowJob : IParallelSystem
    {
        /// <summary>
        /// 控制慢作业完成的信号。
        /// </summary>
        private readonly ManualResetEventSlim _release;

        /// <summary>
        /// 记录慢作业已完成的次数。
        /// </summary>
        public static int Completed;

        /// <summary>
        /// 绑定控制慢作业完成的信号。
        /// </summary>
        /// <param name="release">释放慢作业的信号。</param>
        public SlowJob(ManualResetEventSlim release) => _release = release;

        /// <summary>
        /// 等待快屏障消费者释放信号并更新 X。
        /// </summary>
        /// <param name="queryResult">待处理的实体查询结果。</param>
        /// <param name="updateContext">作业更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            if (!_release.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("快屏障消费者未运行，慢作业无法完成。");

            queryResult.ForEach((ref TestPosition position) => position.X += 1f);
            Interlocked.Increment(ref Completed);
        }
    }

    /// <summary>
    /// 独立更新 Y 的快作业。
    /// </summary>
    private struct FastJob : IParallelSystem
    {
        /// <summary>
        /// 更新所有匹配实体的 Y。
        /// </summary>
        /// <param name="queryResult">待处理的实体查询结果。</param>
        /// <param name="updateContext">作业更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            queryResult.ForEach((ref TestPosition position) => position.Y += 1f);
        }
    }

    /// <summary>
    /// 依次提交慢作业与快作业的系统。
    /// </summary>
    private struct SubmitSlowThenFastSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        /// <summary>
        /// 提交需要独立等待的两个屏障作业。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<SlowJob, SlowBarrier>(new SlowJob(releaseSlowJob!));
            updateContext.AddParallelSystem<FastJob, FastBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 仅读取快屏障结果，并释放尚未完成的慢作业。
    /// </summary>
    private struct FastDependentReadSystem : ISystem
    {
        /// <summary>
        /// 记录消费者运行次数。
        /// </summary>
        public static int Runs;

        /// <summary>
        /// 记录消费者观察到的 Y 最小值。
        /// </summary>
        public static int ObservedMinY;

        /// <summary>
        /// 记录消费者运行时慢作业的完成次数。
        /// </summary>
        public static int ObservedSlowCompleted;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        /// <summary>
        /// 读取快作业结果并记录慢作业是否已完成。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            try
            {
                Runs++;
                ObservedSlowCompleted = Volatile.Read(ref SlowJob.Completed);
                ObservedMinY = QueryMinXY(ref updateContext).MinY;
            }
            finally
            {
                releaseSlowJob!.Set();
            }
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 读取系统注册时声明依赖 PhysicsBarrier：运行前必须等到 X 加 1 的作业完成。
    /// </summary>
    [Fact]
    public void System_WithSingleBarrier_ObservesCompletedJob()
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.ManualBarriers,
        });
        world.AddDefaultFrameSystem<SubmitJobSystem>();
        world.AddDefaultFrameSystem<ReadAfterJobSystem, PhysicsBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 0f });

        world.Update(1f / 60f);

        Assert.Equal(1, ReadAfterJobSystem.Runs);
        Assert.Equal(2, ReadAfterJobSystem.ObservedMinX);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 读取系统注册时声明依赖两个屏障：运行前必须等到两个屏障上的作业都完成。
    /// </summary>
    [Fact]
    public void System_WithMultipleBarriers_ObservesAllCompletedJobs()
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.ManualBarriers,
        });
        world.AddDefaultFrameSystem<SubmitTwoJobsSystem>();
        world.AddDefaultFrameSystem<ReadAfterJobSystem, PhysicsBarrier, AudioBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 1f });

        world.Update(1f / 60f);

        Assert.Equal(1, ReadAfterJobSystem.Runs);
        Assert.Equal(2, ReadAfterJobSystem.ObservedMinX);
        Assert.Equal(2, ReadAfterJobSystem.ObservedMinY);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 声明依赖的屏障本帧从未提交作业：静默跳过等待，系统照常运行。
    /// </summary>
    [Fact]
    public void System_WithNeverSubmittedBarrier_StillRuns()
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.ManualBarriers,
        });
        world.AddDefaultFrameSystem<ReadAfterJobSystem, UnusedBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(1, ReadAfterJobSystem.Runs);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 五个系统链式依赖：每个系统等待上一级屏障的作业完成后运行，验证结果后再提交下一级作业。
    /// 初始 X=1、Y=1；预期链上依次观察到 X=2、X=3、Y=2，最终 X=3、Y=3。
    /// </summary>
    [Fact]
    public void System_WithChainedBarriers_AcrossFiveSystems_ObservesEachStage()
    {
        MiddleOneSystem.Runs = 0;
        MiddleTwoSystem.Runs = 0;
        MiddleThreeSystem.Runs = 0;
        FinalChainReadSystem.Runs = 0;

        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.ManualBarriers,
        });
        world.AddDefaultFrameSystem<SubmitFirstJobSystem>();
        world.AddDefaultFrameSystem<MiddleOneSystem, StageOneBarrier>();
        world.AddDefaultFrameSystem<MiddleTwoSystem, StageTwoBarrier>();
        world.AddDefaultFrameSystem<MiddleThreeSystem, StageThreeBarrier>();
        world.AddDefaultFrameSystem<FinalChainReadSystem, StageFourBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 1f });

        world.Update(1f / 60f);

        Assert.Equal(1, MiddleOneSystem.Runs);
        Assert.Equal(1, MiddleTwoSystem.Runs);
        Assert.Equal(1, MiddleThreeSystem.Runs);
        Assert.Equal(1, FinalChainReadSystem.Runs);

        Assert.Equal(2, MiddleOneSystem.ObservedMinX);
        Assert.Equal(3, MiddleTwoSystem.ObservedMinX);
        Assert.Equal(2, MiddleThreeSystem.ObservedMinY);
        Assert.Equal(3, FinalChainReadSystem.ObservedMinX);
        Assert.Equal(3, FinalChainReadSystem.ObservedMinY);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 验证快屏障消费者不等待无关慢作业，且组结束前完成所有作业。
    /// </summary>
    [Fact]
    public void System_WaitingOnFastBarrier_DoesNotWaitForSlowBarrier()
    {
        FastDependentReadSystem.Runs = 0;
        FastDependentReadSystem.ObservedMinY = 0;
        FastDependentReadSystem.ObservedSlowCompleted = -1;
        SlowJob.Completed = 0;
        using var release = new ManualResetEventSlim();
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.ManualBarriers,
            JobTimeoutMs = 15000,
        });
        releaseSlowJob = release;

        try
        {
            world.AddDefaultFrameSystem<SubmitSlowThenFastSystem>();
            world.AddDefaultFrameSystem<FastDependentReadSystem, FastBarrier>();
            world.InitializeSystems();
            world.StartSystems();
            var entity = world.CreateEntity(new TestPosition { X = 1f, Y = 1f });

            world.Update(1f / 60f);

            Assert.Equal(1, FastDependentReadSystem.Runs);
            Assert.Equal(2, FastDependentReadSystem.ObservedMinY);
            Assert.Equal(0, FastDependentReadSystem.ObservedSlowCompleted);
            Assert.Equal(1, SlowJob.Completed);
            Assert.Equal(2f, world.GetComponent<TestPosition>(entity).X);

            world.StopSystems();
            world.DestroySystems();
        }
        finally
        {
            release.Set();
            releaseSlowJob = null;
        }
    }
}
