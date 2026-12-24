using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// 最小系统生命周期与 <see cref="World.Update(float)"/> 驱动路径。
/// </summary>
public sealed class WorldSystemLifecycleTests
{
    /// <summary>
    /// 记录系统各生命周期回调的调用顺序。
    /// </summary>
    private sealed class CountingSystem : ISystem
    {
        /// <summary>
        /// 生命周期回调的调用记录。
        /// </summary>
        internal static readonly List<string> Calls = new();

        /// <summary>
        /// 记录初始化回调。
        /// </summary>
        /// <param name="createContext">系统创建上下文。</param>
        public void OnCreate(ref SystemCreateContext createContext) => Calls.Add("Create");

        /// <summary>
        /// 记录启动回调。
        /// </summary>
        public void OnStart() => Calls.Add("Start");

        /// <summary>
        /// 记录更新回调。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext) => Calls.Add("Update");

        /// <summary>
        /// 记录停止回调。
        /// </summary>
        public void OnStop() => Calls.Add("Stop");

        /// <summary>
        /// 记录销毁回调。
        /// </summary>
        public void OnDestroy() => Calls.Add("Destroy");
    }

    /// <summary>
    /// 验证显式生命周期回调按顺序执行且停止、销毁不重复调用。
    /// </summary>
    [Fact]
    public void Initialize_Start_Update_RunsOnUpdate()
    {
        CountingSystem.Calls.Clear();
        using var world = new World();
        world.AddDefaultFrameSystem<CountingSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);
        Assert.Equal(new[] { "Create", "Start", "Update" }, CountingSystem.Calls);

        world.StopSystems();
        world.DestroySystems();
        world.StopSystems();
        world.DestroySystems();
        Assert.Equal(new[] { "Create", "Start", "Update", "Stop", "Destroy" }, CountingSystem.Calls);
    }
}
