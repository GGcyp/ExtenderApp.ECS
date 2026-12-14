using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// P3 流水线语义回归测试：BarrierHandle 提交 + Complete 运行时同步（Unity JobHandle.Complete 语义）。
/// </summary>
public sealed class P3BarrierHandleTests
{
    private struct HandleBarrier { }

    private static class HandleState
    {
        public static int Runs;
    }

    private struct BumpJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            queryResult.ForEach((ref TestPosition pos) => pos.X += 1f);
            HandleState.Runs++;
        }
    }

    private struct HandleProducerSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            var handle = updateContext.AddParallelSystemHandle<BumpJob, HandleBarrier>();
            updateContext.Complete(handle); // 提交后立即需要结果：运行时同步
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void BarrierHandle_Complete_ReadsJobResultImmediately()
    {
        HandleState.Runs = 0;

        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.Pipelined,
        });

        world.AddDefaultFrameSystem<HandleProducerSystem>();
        world.InitializeSystems();
        world.StartSystems();

        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 0 });

        world.Update(1f / 60f);

        Assert.Equal(1, HandleState.Runs);
        world.GetComponent(entity, out TestPosition pos);
        Assert.Equal(2f, pos.X); // 作业已完成且结果立即可见

        world.StopSystems();
        world.DestroySystems();
    }

    // 自定义系统组：在默认组与呈现组之后运行，组结束后回放命令缓冲。
    private static class CustomGroupState
    {
        public static int NextIndex;
        public static int DefaultIndex = -1;
        public static int CustomIndex = -1;
    }

    private struct DefaultMarkSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => CustomGroupState.DefaultIndex = CustomGroupState.NextIndex++;

        public void OnStop() { }
        public void OnDestroy() { }
    }

    private struct CustomGroupSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            CustomGroupState.CustomIndex = CustomGroupState.NextIndex++;
            var virtualEntity = updateContext.CommandBuffer.CreateEntity();
            updateContext.CommandBuffer.AddComponent(virtualEntity, new TestPosition { X = 7, Y = 0 });
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void CustomSystemGroup_RunsAfterDefaultGroup_AndPlaybackApplies()
    {
        CustomGroupState.NextIndex = 0;
        CustomGroupState.DefaultIndex = -1;
        CustomGroupState.CustomIndex = -1;

        using var world = new World();
        world.AddDefaultFrameSystem<DefaultMarkSystem>();
        var customGroup = world.AddSystemGroup("CustomLogic");
        customGroup.AddSystem<CustomGroupSystem>();

        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.True(CustomGroupState.DefaultIndex >= 0);
        Assert.True(CustomGroupState.CustomIndex >= 0);
        Assert.True(CustomGroupState.DefaultIndex < CustomGroupState.CustomIndex,
            "自定义组必须在默认组之后运行。");
        Assert.Equal(1, world.GetEntityCount()); // 自定义组命令同帧回放

        world.StopSystems();
        world.DestroySystems();
    }
}
