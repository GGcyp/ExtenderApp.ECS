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
/// 验证主线程消费者等待已声明的作业依赖，且不受无关作业阻塞。
/// </summary>
public sealed class WorldSystemBarrierTests
{
    /// <summary>
    /// 常规依赖测试的实体数量，覆盖多个原型分块。
    /// </summary>
    private const int EntityCount = 5000;

    /// <summary>
    /// 快作业消费者用于释放慢作业的信号。
    /// </summary>
    private static ManualResetEventSlim? releaseSlowJob;

    /// <summary>
    /// 并行作业：把每个实体的 TestPosition.X 加 1；休眠放大竞态窗口。
    /// </summary>
    private struct IncrementXJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            queryResult.ForEach((ref TestPosition position) => position.X += 1f);
        }
    }

    /// <summary>
    /// 并行作业：把每个实体的 TestPosition.Y 加 1。
    /// </summary>
    private struct IncrementYJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            queryResult.ForEach((ref TestPosition position) => position.Y += 1f);
        }
    }

    /// <summary>
    /// 每帧提交 X 增量作业。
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
        /// 提交位置横坐标增量作业。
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
    /// 提交两个写入同一组件的作业，让 Y 等待 X 完成。
    /// </summary>
    private struct SubmitTwoJobsSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        /// <summary>
        /// 将横坐标更新句柄传给纵坐标作业，避免整值写回相互覆盖。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            var x = updateContext.AddParallelSystem<IncrementXJob>();
            updateContext.AddParallelSystem<IncrementYJob>(x);
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 读取系统：记录本帧观察到的 X/Y 最小值（若依赖等待生效，作业必然已完成）。
    /// </summary>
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

    /// <summary>
    /// 依赖链第 1 个系统，提交第一次 X 更新。
    /// </summary>
    private struct SubmitFirstJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        /// <summary>
        /// 提交依赖链的第一个作业。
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
    /// 依赖链第 2 个系统，读取 X 后再次更新 X。
    /// </summary>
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

        /// <summary>
        /// 读取第一批结果并提交第二次横坐标更新。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            ObservedMinX = QueryMinXY(ref updateContext).MinX;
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
    /// 依赖链第 3 个系统，读取 X 后更新 Y。
    /// </summary>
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

        /// <summary>
        /// 读取横坐标并提交第一次纵坐标更新。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            ObservedMinX = QueryMinXY(ref updateContext).MinX;
            updateContext.AddParallelSystem<IncrementYJob>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 依赖链第 4 个系统，读取 Y 后再次更新 Y。
    /// </summary>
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

        /// <summary>
        /// 读取纵坐标并提交第二次纵坐标更新。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            ObservedMinY = QueryMinXY(ref updateContext).MinY;
            updateContext.AddParallelSystem<IncrementYJob>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 依赖链第 5 个系统，读取最终的 X 和 Y。
    /// </summary>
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
    /// 等待快作业消费者释放后才完成的慢作业。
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
        /// 等待快作业消费者释放信号并更新 X。
        /// </summary>
        /// <param name="queryResult">待处理的实体查询结果。</param>
        /// <param name="updateContext">作业更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            if (!_release.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("快作业消费者未运行，慢作业无法完成。");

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
        /// 提交需要独立等待的两个依赖作业。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<SlowJob>(new SlowJob(releaseSlowJob!));
            updateContext.AddParallelSystem<FastJob>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 仅读取快作业结果，并释放尚未完成的慢作业。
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
    /// 读取系统注册时声明依赖 IncrementXJob：运行前必须等到 X 加 1 的作业完成。
    /// </summary>
    [Fact]
    public void System_WithSingleBarrier_ObservesCompletedJob()
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });
        world.AddDefaultFrameSystem<SubmitJobSystem>();
        world.AddDefaultFrameSystem<ReadAfterJobSystem>().DependsOn<IncrementXJob>();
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
    /// 同一位置组件的两个写者按顺序执行，消费者等待两项结果。
    /// </summary>
    [Fact]
    public void System_WithMultipleBarriers_ObservesAllCompletedJobs()
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });
        world.AddDefaultFrameSystem<SubmitTwoJobsSystem>();
        world.AddDefaultFrameSystem<ReadAfterJobSystem>().DependsOn<IncrementXJob>().DependsOn<IncrementYJob>();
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
    /// 同一作业同时声明必需和可选时，缺少提交必须阻止消费者运行。
    /// </summary>
    /// <param name="optionalFirst">是否先声明可选依赖。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingRequiredJobBlocksConsumer(bool optionalFirst)
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled
        });
        var consumer = world.AddDefaultFrameSystem<ReadAfterJobSystem>();
        if (optionalFirst)
            consumer.DependsOnIfSubmitted<IncrementXJob>().DependsOn<IncrementXJob>();
        else
            consumer.DependsOn<IncrementXJob>().DependsOnIfSubmitted<IncrementXJob>();
        world.InitializeSystems();
        world.StartSystems();
        var error = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        var missing = Assert.IsType<InvalidOperationException>(Assert.Single(error.InnerExceptions));
        Assert.Contains(nameof(IncrementXJob), missing.Message);
        Assert.Equal(0, ReadAfterJobSystem.Runs);
    }

    /// <summary>
    /// 未提交可选作业时，系统照常运行。
    /// </summary>
    [Fact]
    public void System_WithNeverSubmittedBarrier_StillRuns()
    {
        ReadAfterJobSystem.Runs = 0;
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });
        world.AddDefaultFrameSystem<ReadAfterJobSystem>().DependsOnIfSubmitted<IncrementXJob>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(1, ReadAfterJobSystem.Runs);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 五个系统链式依赖：每个系统等待上一级依赖的作业完成后运行，验证结果后再提交下一级作业。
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
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });
        world.AddDefaultFrameSystem<SubmitFirstJobSystem>();
        world.AddDefaultFrameSystem<MiddleOneSystem>().DependsOn<IncrementXJob>();
        world.AddDefaultFrameSystem<MiddleTwoSystem>().DependsOn<IncrementXJob>();
        world.AddDefaultFrameSystem<MiddleThreeSystem>().DependsOn<IncrementYJob>();
        world.AddDefaultFrameSystem<FinalChainReadSystem>().DependsOn<IncrementYJob>();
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
    /// 验证快作业消费者不等待无关慢作业，且组结束前完成所有作业。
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
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
            JobTimeoutMs = 15000,
        });
        releaseSlowJob = release;

        try
        {
            world.AddDefaultFrameSystem<SubmitSlowThenFastSystem>();
            world.AddDefaultFrameSystem<FastDependentReadSystem>().DependsOn<FastJob>();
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
