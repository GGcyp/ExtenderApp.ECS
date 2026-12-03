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
/// 并行作业执行时短暂休眠以放大竞态窗口——若无屏障等待，读取系统几乎必然读到未完成数据。
/// </summary>
public sealed class WorldSystemBarrierTests
{
    /// <summary>屏障标记类型（空结构体，仅作编译期标识）。</summary>
    private struct PhysicsBarrier
    {
    }

    /// <summary>每个测试创建的实体数量：足够大，让并行作业有可观执行时间，避免“作业瞬间完成”掩盖竞态。</summary>
    private const int EntityCount = 200000;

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

    /// <summary>上界测试：慢作业屏障（sleep 300ms）。</summary>
    private struct SlowBarrier
    {
    }

    /// <summary>上界测试：快作业屏障（sleep 20ms）。</summary>
    private struct FastBarrier
    {
    }

    /// <summary>并行作业：把每个实体的 TestPosition.X 加 1；休眠放大竞态窗口。</summary>
    private struct IncrementXJob : IParallelSystem<TestPosition>
    {
        public void OnUpdate(JobEntityQuery<TestPosition> queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            foreach (var row in queryResult)
            {
                row.Deconstruct(out RefRW<TestPosition> position);
                position.Value.X += 1f;
            }
        }
    }

    /// <summary>并行作业：把每个实体的 TestPosition.Y 加 1。</summary>
    private struct IncrementYJob : IParallelSystem<TestPosition>
    {
        public void OnUpdate(JobEntityQuery<TestPosition> queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            foreach (var row in queryResult)
            {
                row.Deconstruct(out RefRW<TestPosition> position);
                position.Value.Y += 1f;
            }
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
            updateContext.AddParallelSystem<IncrementXJob, TestPosition, PhysicsBarrier>();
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
            updateContext.AddParallelSystem<IncrementXJob, TestPosition, PhysicsBarrier>();
            updateContext.AddParallelSystem<IncrementYJob, TestPosition, AudioBarrier>();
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
            updateContext.AddParallelSystem<IncrementXJob, TestPosition, StageOneBarrier>();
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
            updateContext.AddParallelSystem<IncrementXJob, TestPosition, StageTwoBarrier>();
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
            updateContext.AddParallelSystem<IncrementYJob, TestPosition, StageThreeBarrier>();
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
            updateContext.AddParallelSystem<IncrementYJob, TestPosition, StageFourBarrier>();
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

    /// <summary>上界测试：慢作业（sleep 300ms），把 X 加 1。</summary>
    private struct SlowJob : IParallelSystem<TestPosition>
    {
        public void OnUpdate(JobEntityQuery<TestPosition> queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(300);
            foreach (var row in queryResult)
            {
                row.Deconstruct(out RefRW<TestPosition> position);
                position.Value.X += 1f;
            }
        }
    }

    /// <summary>上界测试：快作业（sleep 20ms），把 Y 加 1。</summary>
    private struct FastJob : IParallelSystem<TestPosition>
    {
        public void OnUpdate(JobEntityQuery<TestPosition> queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(20);
            foreach (var row in queryResult)
            {
                row.Deconstruct(out RefRW<TestPosition> position);
                position.Value.Y += 1f;
            }
        }
    }

    /// <summary>上界测试提交系统：先提交慢作业到 SlowBarrier，再提交快作业到 FastBarrier。</summary>
    private struct SubmitSlowThenFastSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<SlowJob, TestPosition, SlowBarrier>();
            FastDependentReadSystem.SubmitTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            updateContext.AddParallelSystem<FastJob, TestPosition, FastBarrier>();
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>上界测试读取系统：依赖 FastBarrier，记录从快作业提交到本系统运行的耗时并观察 Y。</summary>
    private struct FastDependentReadSystem : ISystem
    {
        public static long SubmitTimestamp;
        public static int Runs;
        public static double ElapsedMs;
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
            ElapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - SubmitTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            ObservedMinY = QueryMinXY(ref updateContext).MinY;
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
        using var world = new World();
        world.AddDefaultFrameSystem<SubmitJobSystem>();
        world.AddDefaultFrameSystem<ReadAfterJobSystem, PhysicsBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 0f });

        world.Update(1f / 60f);

        Assert.True(ReadAfterJobSystem.Runs > 0);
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
        using var world = new World();
        world.AddDefaultFrameSystem<SubmitTwoJobsSystem>();
        world.AddDefaultFrameSystem<ReadAfterJobSystem, PhysicsBarrier, AudioBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 1f });

        world.Update(1f / 60f);

        Assert.True(ReadAfterJobSystem.Runs > 0);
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
        using var world = new World();
        world.AddDefaultFrameSystem<ReadAfterJobSystem, UnusedBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.True(ReadAfterJobSystem.Runs > 0);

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

        using var world = new World();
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

        Assert.True(MiddleOneSystem.Runs > 0);
        Assert.True(MiddleTwoSystem.Runs > 0);
        Assert.True(MiddleThreeSystem.Runs > 0);
        Assert.True(FinalChainReadSystem.Runs > 0);

        Assert.Equal(2, MiddleOneSystem.ObservedMinX);
        Assert.Equal(3, MiddleTwoSystem.ObservedMinX);
        Assert.Equal(2, MiddleThreeSystem.ObservedMinY);
        Assert.Equal(3, FinalChainReadSystem.ObservedMinX);
        Assert.Equal(3, FinalChainReadSystem.ObservedMinY);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 上界验证：等待 FastBarrier 不应退化为等待 SlowBarrier 的慢作业（sleep 300ms）。
    /// 依赖 FastBarrier 的读取系统应在快作业完成（约 20ms+遍历）后即运行，远早于慢作业完成。
    /// 前提：机器至少 2 个 worker（处理器数 &gt;= 3，见 Settings.MaxParallelProcessorCount），否则快作业排队在慢作业之后，
    /// 时间断言无意义（此时仅验证数据正确性）。另注：主线程等待时会协助排空，极小概率抢到慢作业自行执行，属实现允许的行为。
    /// </summary>
    [Fact]
    public void System_WaitingOnFastBarrier_DoesNotWaitForSlowBarrier()
    {
        FastDependentReadSystem.Runs = 0;
        using var world = new World();
        world.AddDefaultFrameSystem<SubmitSlowThenFastSystem>();
        world.AddDefaultFrameSystem<FastDependentReadSystem, FastBarrier>();
        world.InitializeSystems();
        world.StartSystems();

        for (int i = 0; i < 5000; i++)
            world.CreateEntity(new TestPosition { X = 1f, Y = 1f });

        world.Update(1f / 60f);

        Assert.True(FastDependentReadSystem.Runs > 0);
        Assert.Equal(2, FastDependentReadSystem.ObservedMinY);

        if (Environment.ProcessorCount >= 3)
        {
            Assert.True(
                FastDependentReadSystem.ElapsedMs < 150,
                $"等待 FastBarrier 耗时 {FastDependentReadSystem.ElapsedMs:F0}ms，疑似退化为等待了慢屏障（300ms）。");
        }

        world.StopSystems();
        world.DestroySystems();
    }
}
