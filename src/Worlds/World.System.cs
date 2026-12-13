using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Systems;

namespace ExtenderApp.ECS
{
    /// <summary>
    /// World 上系统注册、显式生命周期与主循环入口。
    /// </summary>
    public partial class World
    {
        private bool _systemsCreated;
        private bool _systemsStarted;

        /// <summary>
        /// 更新循环重入标志：系统 OnUpdate 内再次调用 World 更新入口时抛出，防止静默重入调度组。
        /// </summary>
        private bool _updateInProgress;

        /// <summary>
        /// 触发系统创建阶段。
        /// </summary>
        public void InitializeSystems()
        {
            ThrowIfNotMainThread();
            if (_systemsCreated)
                throw new InvalidOperationException("系统已初始化，勿重复调用 InitializeSystems。");

            SGManager.OnCreate(this);
            _systemsCreated = true;
        }

        /// <summary>
        /// 触发系统启动阶段。
        /// </summary>
        public void StartSystems()
        {
            ThrowIfNotMainThread();
            if (!_systemsCreated)
                throw new InvalidOperationException("请先调用 InitializeSystems。");

            if (_systemsStarted)
                throw new InvalidOperationException("系统已处于启动状态，勿重复调用 StartSystems。");

            SGManager.OnStart();
            _systemsStarted = true;
        }

        /// <summary>
        /// 触发系统停止阶段。
        /// </summary>
        public void StopSystems()
        {
            ThrowIfNotMainThread();
            if (!_systemsStarted)
                return;

            SGManager.OnStop();
            _systemsStarted = false;
        }

        /// <summary>
        /// 触发系统销毁阶段。
        /// </summary>
        public void DestroySystems()
        {
            ThrowIfNotMainThread();
            if (!_systemsCreated)
                return;

            if (_systemsStarted)
            {
                SGManager.OnStop();
                _systemsStarted = false;
            }

            SGManager.OnDestroy();
            _systemsCreated = false;
        }

        /// <summary>
        /// 向默认每帧组注册系统。
        /// </summary>
        /// <param name="afterBarriers">系统声明的前置作业屏障标记类型（如 <c>typeof(PhysicsBarrier)</c>）；运行前等待这些屏障上的并行作业完成。</param>
        public void AddDefaultFrameSystem<TSystem>(params Type[]? afterBarriers) where TSystem : ISystem, new()
            => SGManager.AddSystem<TSystem>(WorldSystemGroupNames.DefaultGroup, afterBarriers);

        /// <summary>
        /// 向默认每帧组注册系统，并声明其依赖屏障 <typeparamref name="TBarrier"/>（该屏障上的并行作业完成后才运行本系统）。
        /// </summary>
        public void AddDefaultFrameSystem<TSystem, TBarrier>() where TSystem : ISystem, new() where TBarrier : struct
            => AddDefaultFrameSystem<TSystem>(typeof(TBarrier));

        /// <summary>
        /// 向默认每帧组注册系统，并声明其依赖两个屏障。
        /// </summary>
        public void AddDefaultFrameSystem<TSystem, TBarrier1, TBarrier2>() where TSystem : ISystem, new() where TBarrier1 : struct where TBarrier2 : struct
            => AddDefaultFrameSystem<TSystem>(typeof(TBarrier1), typeof(TBarrier2));

        /// <summary>
        /// 向默认每帧组注册系统，并声明其依赖三个屏障。
        /// </summary>
        public void AddDefaultFrameSystem<TSystem, TBarrier1, TBarrier2, TBarrier3>() where TSystem : ISystem, new() where TBarrier1 : struct where TBarrier2 : struct where TBarrier3 : struct
            => AddDefaultFrameSystem<TSystem>(typeof(TBarrier1), typeof(TBarrier2), typeof(TBarrier3));

        /// <summary>
        /// 向呈现每帧组（名 <see cref="WorldSystemGroupNames.PresentationGroup"/>）注册系统。
        /// </summary>
        /// <param name="afterBarriers">系统声明的前置作业屏障标记类型；运行前等待这些屏障上的并行作业完成。</param>
        public void AddRenderingFrameSystem<TSystem>(params Type[]? afterBarriers) where TSystem : ISystem, new()
            => SGManager.AddSystem<TSystem>(WorldSystemGroupNames.PresentationGroup, afterBarriers);

        /// <summary>
        /// 向呈现每帧组注册系统，并声明其依赖屏障 <typeparamref name="TBarrier"/>。
        /// </summary>
        public void AddRenderingFrameSystem<TSystem, TBarrier>() where TSystem : ISystem, new() where TBarrier : struct
            => AddRenderingFrameSystem<TSystem>(typeof(TBarrier));

        /// <summary>
        /// 向呈现每帧组注册系统，并声明其依赖两个屏障。
        /// </summary>
        public void AddRenderingFrameSystem<TSystem, TBarrier1, TBarrier2>() where TSystem : ISystem, new() where TBarrier1 : struct where TBarrier2 : struct
            => AddRenderingFrameSystem<TSystem>(typeof(TBarrier1), typeof(TBarrier2));

        /// <summary>
        /// 向呈现每帧组注册系统，并声明其依赖三个屏障。
        /// </summary>
        public void AddRenderingFrameSystem<TSystem, TBarrier1, TBarrier2, TBarrier3>() where TSystem : ISystem, new() where TBarrier1 : struct where TBarrier2 : struct where TBarrier3 : struct
            => AddRenderingFrameSystem<TSystem>(typeof(TBarrier1), typeof(TBarrier2), typeof(TBarrier3));

        /// <summary>
        /// 向固定步长组（名 <see cref="WorldSystemGroupNames.FixedGroup"/>）注册系统。
        /// </summary>
        /// <param name="afterBarriers">系统声明的前置作业屏障标记类型；运行前等待这些屏障上的并行作业完成。</param>
        public void AddFixedUpdateSystem<TSystem>(params Type[]? afterBarriers) where TSystem : ISystem, new()
            => SGManager.AddFixedSystem<TSystem>(afterBarriers);

        /// <summary>
        /// 向固定步长组注册系统，并声明其依赖屏障 <typeparamref name="TBarrier"/>。
        /// </summary>
        public void AddFixedUpdateSystem<TSystem, TBarrier>() where TSystem : ISystem, new() where TBarrier : struct
            => AddFixedUpdateSystem<TSystem>(typeof(TBarrier));

        /// <summary>
        /// 向固定步长组注册系统，并声明其依赖两个屏障。
        /// </summary>
        public void AddFixedUpdateSystem<TSystem, TBarrier1, TBarrier2>() where TSystem : ISystem, new() where TBarrier1 : struct where TBarrier2 : struct
            => AddFixedUpdateSystem<TSystem>(typeof(TBarrier1), typeof(TBarrier2));

        /// <summary>
        /// 向固定步长组注册系统，并声明其依赖三个屏障。
        /// </summary>
        public void AddFixedUpdateSystem<TSystem, TBarrier1, TBarrier2, TBarrier3>() where TSystem : ISystem, new() where TBarrier1 : struct where TBarrier2 : struct where TBarrier3 : struct
            => AddFixedUpdateSystem<TSystem>(typeof(TBarrier1), typeof(TBarrier2), typeof(TBarrier3));

        /// <summary>
        /// 在单帧内完整驱动所有每帧系统组（含模拟与渲染组），每组结束后回放命令缓冲，并将内部时间与 <see cref="SystemUpdateContext.FrameIndex"/> 的权威值各推进一帧。
        /// </summary>
        /// <remarks>
        /// 逻辑组产生的结构命令会在呈现组运行前回放。若宿主需要「多倍模拟步 + 单次呈现」，请改用 <see cref="UpdateSimulation"/> 与 <see cref="UpdatePresentation"/>。
        /// </remarks>
        /// <param name="deltaTime">本帧与上一帧之间的时间间隔（秒）。</param>
        public void Update(float deltaTime)
            => RunGuarded(nameof(Update), deltaTime, SGManager.OnUpdate);

        /// <summary>
        /// 驱动每帧逻辑组（<see cref="WorldSystemGroupNames.DefaultGroup"/>）；组结束后回放命令缓冲；推进世界累计时间与帧序号。
        /// </summary>
        /// <remarks>
        /// <see cref="SystemUpdateContext.FrameIndex"/> 与累计时间仅在此类「模拟 tick」调用后递增。典型宿主：同一墙钟帧内多次调用本方法进行固定步长或子步模拟，再调用一次 <see cref="UpdatePresentation"/>。
        /// </remarks>
        /// <param name="deltaTime">本模拟步的时间间隔（秒）。</param>
        public void UpdateSimulation(float deltaTime)
            => RunGuarded(nameof(UpdateSimulation), deltaTime, SGManager.OnUpdateSimulation);

        /// <summary>
        /// 仅驱动渲染每帧系统组；组结束后回放命令缓冲；不推进累计时间与帧序号。
        /// </summary>
        /// <remarks>
        /// 呈现阶段使用的 <see cref="SystemUpdateContext.Time"/> 与 <see cref="SystemUpdateContext.FrameIndex"/> 为当前已模拟到的权威值，不会在呈现调用中额外递增。典型宿主：每个显示帧在若干次 <see cref="UpdateSimulation"/> 之后调用一次本方法。
        /// </remarks>
        /// <param name="deltaTime">本呈现步的时间间隔（秒），供渲染侧计算插值等用途。</param>
        public void UpdatePresentation(float deltaTime)
            => RunGuarded(nameof(UpdatePresentation), deltaTime, SGManager.OnUpdatePresentation);

        /// <summary>
        /// 驱动固定步长系统组并回放命令缓冲；成功后推进 <see cref="SystemUpdateContext.FixedTime"/> 与 <see cref="SystemUpdateContext.FixedTick"/>。
        /// </summary>
        public void FixedUpdate(float deltaTime)
            => RunGuarded(nameof(FixedUpdate), deltaTime, SGManager.OnFixedUpdate);

        /// <summary>
        /// 更新入口的统一前置检查与重入防护：线程校验、生命周期校验、重入标志置位，异常后复位。
        /// </summary>
        private void RunGuarded(string operationName, float deltaTime, Action<float> update)
        {
            ThrowIfNotMainThread();
            ThrowIfSystemsRunning(operationName);
            if (_updateInProgress)
                throw new InvalidOperationException("禁止在系统更新期间重入 World 更新循环。");

            _updateInProgress = true;
            try
            {
                update(deltaTime);
            }
            finally
            {
                _updateInProgress = false;
            }
        }

        private void ThrowIfSystemsRunning(string operationName)
        {
            if (!_systemsCreated || !_systemsStarted)
            {
                throw new InvalidOperationException(
                    $"{operationName} 前须先依次调用 InitializeSystems 与 StartSystems。");
            }
        }
    }
}
