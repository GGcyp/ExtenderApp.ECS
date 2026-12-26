using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// P2 调度语义增强回归测试：RunBeforeSystems 静态依赖边、FaultWorld 故障策略、
/// Tick 累加器与插值因子、SetSystemEnabled 运行期启停。
/// </summary>
public sealed class P2SchedulerFeatureTests
{
    private static class ProduceOrderState
    {
        public static int NextIndex;
        public static int ProducerIndex = -1;
        public static int ConsumerIndex = -1;
    }

    private struct ProduceJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext) { }
    }

    /// <summary>
    /// 记录系统运行顺序并提交消费者需要的作业。
    /// </summary>
    private struct BarrierProducerSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        /// <summary>
        /// 记录提交系统顺序并发布生产作业。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            ProduceOrderState.ProducerIndex = ProduceOrderState.NextIndex++;
            updateContext.AddParallelSystem<ProduceJob>();
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    private struct BarrierConsumerSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => ProduceOrderState.ConsumerIndex = ProduceOrderState.NextIndex++;

        public void OnStop() { }
        public void OnDestroy() { }
    }

    /// <summary>
    /// 反序注册时先按系统顺序提交，再按作业类型等待。
    /// </summary>
    [Fact]
    public void RunBeforeSystems_ProducerRunsBeforeConsumer_DespiteRegistrationOrder()
    {
        ProduceOrderState.NextIndex = 0;
        ProduceOrderState.ProducerIndex = -1;
        ProduceOrderState.ConsumerIndex = -1;

        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });

        world.AddDefaultFrameSystem<BarrierConsumerSystem>(new SystemConfig
        {
            RunBeforeSystems = [typeof(BarrierProducerSystem)],
        }).DependsOn<ProduceJob>();
        world.AddDefaultFrameSystem<BarrierProducerSystem>();

        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        world.Update(1f / 60f);

        Assert.True(ProduceOrderState.ProducerIndex >= 0);
        Assert.True(ProduceOrderState.ConsumerIndex >= 0);
        Assert.True(ProduceOrderState.ProducerIndex < ProduceOrderState.ConsumerIndex,
            "生产者必须先于消费者运行（RunBeforeSystems 静态边）。");

        world.StopSystems();
        world.DestroySystems();
    }

    // FaultWorld：首个系统异常后停止剩余系统、世界进入故障状态，ResetAfterFault 后恢复。
    private static class FaultState
    {
        public static int FirstRuns;
        public static int SecondRuns;
    }

    private struct FaultyFirstSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            FaultState.FirstRuns++;
            if (FaultState.FirstRuns == 1)
                throw new InvalidOperationException("fault-boom");
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    private struct SecondSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }
        public void OnUpdate(ref SystemUpdateContext updateContext) => FaultState.SecondRuns++;
        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void FaultWorld_StopsRemainingSystems_AndRecoversAfterReset()
    {
        FaultState.FirstRuns = 0;
        FaultState.SecondRuns = 0;

        using var world = new World(new WorldOptions
        {
            OnSystemException = SystemExceptionPolicy.FaultWorld,
        });

        world.AddDefaultFrameSystem<FaultyFirstSystem>();
        world.AddDefaultFrameSystem<SecondSystem>();
        world.InitializeSystems();
        world.StartSystems();

        Assert.Throws<AggregateException>(() => world.Update(1f / 60f));

        Assert.Equal(1, FaultState.FirstRuns);
        Assert.Equal(0, FaultState.SecondRuns); // 故障后剩余系统未运行

        // 故障状态下后续更新被拒
        Assert.Throws<InvalidOperationException>(() => world.Update(1f / 60f));

        world.ResetAfterFault();
        world.Update(1f / 60f); // 恢复后第一系统不再抛，第二系统运行

        Assert.Equal(2, FaultState.FirstRuns);
        Assert.Equal(1, FaultState.SecondRuns);

        world.StopSystems();
        world.DestroySystems();
    }

    // Tick：累加器按固定步长拆分，呈现组收到插值因子。
    private static class TickState
    {
        public static int FixedRuns;
        public static float PresentAlpha = -1f;
    }

    private struct TickFixedSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }
        public void OnUpdate(ref SystemUpdateContext updateContext) => TickState.FixedRuns++;
        public void OnStop() { }
        public void OnDestroy() { }
    }

    private struct TickPresentSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }
        public void OnUpdate(ref SystemUpdateContext updateContext) => TickState.PresentAlpha = updateContext.Alpha;
        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void Tick_Accumulator_SplitsFixedStepsAndInterpolatesPresentation()
    {
        TickState.FixedRuns = 0;
        TickState.PresentAlpha = -1f;

        using var world = new World(new WorldOptions
        {
            FixedDeltaTime = 0.1f,
        });

        world.AddFixedUpdateSystem<TickFixedSystem>();
        world.AddRenderingFrameSystem<TickPresentSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Tick(0.35f); // 3 次固定步长 + 1 次呈现（alpha ≈ 0.5）

        Assert.Equal(3, TickState.FixedRuns);
        Assert.True(Math.Abs(TickState.PresentAlpha - 0.5f) < 0.01f,
            $"alpha 应为约 0.5，实际 {TickState.PresentAlpha}");

        world.StopSystems();
        world.DestroySystems();
    }

    // SetSystemEnabled：禁用系统在更新中跳过，重新启用后恢复。
    private static class EnabledState
    {
        public static int Runs;
    }

    private struct ToggleSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }
        public void OnUpdate(ref SystemUpdateContext updateContext) => EnabledState.Runs++;
        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void SetSystemEnabled_DisabledSystemSkipped_ReenabledRuns()
    {
        EnabledState.Runs = 0;

        using var world = new World();
        world.AddDefaultFrameSystem<ToggleSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);
        Assert.Equal(1, EnabledState.Runs);

        world.SetSystemEnabled<ToggleSystem>(false);
        world.Update(1f / 60f);
        Assert.Equal(1, EnabledState.Runs); // 禁用：不运行

        world.SetSystemEnabled<ToggleSystem>(true);
        world.Update(1f / 60f);
        Assert.Equal(2, EnabledState.Runs);

        world.StopSystems();
        world.DestroySystems();
    }
}
