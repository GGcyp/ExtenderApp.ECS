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
        /// Tick 累加器的固定步长余量（秒）。
        /// </summary>
        private double _fixedAccumulator;

        /// <summary>
        /// 当前更新阶段是否允许直接结构修改；由调度器在运行每个系统前后切换。
        /// </summary>
        private bool _directStructuralChangeAllowed;

        /// <summary>
        /// 触发系统创建阶段。
        /// </summary>
        public void InitializeSystems()
        {
            ThrowIfNotMainThread();
            if (_systemsCreated)
                throw new InvalidOperationException("系统已初始化，勿重复调用 InitializeSystems。");

            _fixedAccumulator = 0;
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
            if (PJManager.OutstandingJobs != 0)
                throw new InvalidOperationException("并行作业仍在运行，暂时无法停止或销毁系统。");
            if (_updateInProgress)
                throw new InvalidOperationException("禁止在系统更新期间调用 StopSystems。");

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
            if (PJManager.OutstandingJobs != 0)
                throw new InvalidOperationException("并行作业仍在运行，暂时无法停止或销毁系统。");
            if (_updateInProgress)
                throw new InvalidOperationException("禁止在系统更新期间调用 DestroySystems。");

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
            => AddDefaultFrameSystem<TSystem>(new SystemConfig { AfterBarriers = afterBarriers });

        /// <summary>
        /// 按完整调度配置向默认每帧组注册系统。
        /// </summary>
        /// <param name="config">系统调度配置：直接结构修改权限、屏障依赖与运行顺序。</param>
        public void AddDefaultFrameSystem<TSystem>(in SystemConfig config = default) where TSystem : ISystem, new()
        {
            ThrowIfUpdateInProgress();
            SGManager.AddSystem<TSystem>(WorldSystemGroupNames.DefaultGroup, config);
        }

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
            => AddRenderingFrameSystem<TSystem>(new SystemConfig { AfterBarriers = afterBarriers });

        /// <summary>
        /// 按完整调度配置向呈现每帧组注册系统。
        /// </summary>
        /// <param name="config">系统调度配置：直接结构修改权限、屏障依赖与运行顺序。</param>
        public void AddRenderingFrameSystem<TSystem>(in SystemConfig config = default) where TSystem : ISystem, new()
        {
            ThrowIfUpdateInProgress();
            SGManager.AddSystem<TSystem>(WorldSystemGroupNames.PresentationGroup, config);
        }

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
            => AddFixedUpdateSystem<TSystem>(new SystemConfig { AfterBarriers = afterBarriers });

        /// <summary>
        /// 按完整调度配置向固定步长组注册系统。
        /// </summary>
        /// <param name="config">系统调度配置：直接结构修改权限、屏障依赖与运行顺序。</param>
        public void AddFixedUpdateSystem<TSystem>(in SystemConfig config = default) where TSystem : ISystem, new()
        {
            ThrowIfUpdateInProgress();
            SGManager.AddFixedSystem<TSystem>(config);
        }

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
        /// 依次驱动呈现组和自定义组，每组结束后回放命令缓冲，不推进累计时间与帧序号。
        /// </summary>
        /// <remarks>
        /// 呈现阶段使用的 <see cref="SystemUpdateContext.Time"/> 与 <see cref="SystemUpdateContext.FrameIndex"/> 为当前已模拟到的权威值，不会在呈现调用中额外递增。典型宿主：每个显示帧在若干次 <see cref="UpdateSimulation"/> 之后调用一次本方法。
        /// </remarks>
        /// <param name="deltaTime">本呈现步的时间间隔（秒），供渲染侧计算插值等用途。</param>
        public void UpdatePresentation(float deltaTime)
            => UpdatePresentation(deltaTime, 1f);

        /// <summary>
        /// 驱动呈现组，并传入插值因子 <paramref name="alpha"/>（累加器余量 / 固定步长）。
        /// </summary>
        public void UpdatePresentation(float deltaTime, float alpha)
            => RunGuarded(nameof(UpdatePresentation), deltaTime, d => SGManager.OnUpdatePresentation(d, alpha));

        /// <summary>
        /// 驱动固定步长系统组并回放命令缓冲；成功后推进 <see cref="SystemUpdateContext.FixedTime"/> 与 <see cref="SystemUpdateContext.FixedTick"/>。
        /// </summary>
        public void FixedUpdate(float deltaTime)
            => RunGuarded(nameof(FixedUpdate), deltaTime, SGManager.OnFixedUpdate);

        /// <summary>
        /// 单墙钟帧驱动：累加器按 <see cref="WorldOptions.FixedDeltaTime"/> 拆分执行 N 次固定步长逻辑，
        /// 超过 MaxFixedStepsPerTick 的整步会被丢弃，保留余量用于呈现组插值，随后执行自定义组。
        /// </summary>
        /// <param name="deltaTime">本墙钟帧与上一帧的时间间隔（秒）。</param>
        public void Tick(float deltaTime)
            => RunGuarded(nameof(Tick), deltaTime, RunTick);

        private void RunTick(float deltaTime)
        {
            double step = Options.FixedDeltaTime;
            _fixedAccumulator += deltaTime;
            double budget = Options.MaxFixedStepsPerTick * step;
            if (_fixedAccumulator >= budget + step)
                _fixedAccumulator = budget + _fixedAccumulator % step;

            for (int i = 0; i < Options.MaxFixedStepsPerTick && _fixedAccumulator >= step; i++)
            {
                SGManager.OnFixedUpdate(Options.FixedDeltaTime);
                _fixedAccumulator -= step;
                if (IsDisposed)
                    return;
            }

            SGManager.OnUpdatePresentation(deltaTime, (float)(_fixedAccumulator / step));
        }

        /// <summary>
        /// 更新入口的统一前置检查与重入防护：线程校验、生命周期校验、重入标志置位，异常后复位。
        /// </summary>
        private void RunGuarded(string operationName, float deltaTime, Action<float> update)
        {
            ThrowIfNotMainThread();
            ThrowIfDisposed();
            if (!float.IsFinite(deltaTime) || deltaTime < 0)
                throw new ArgumentOutOfRangeException(nameof(deltaTime), "时间间隔必须是非负有限值。");
            if (_faulted || PJManager.HasTimedOut)
                throw new InvalidOperationException($"World“{Name}”处于故障状态，请调用 ResetAfterFault 后重试。");

            ThrowIfSystemsRunning(operationName);
            if (_updateInProgress || Structure.IsDestroying || CommandReader.IsPlaying)
                throw new InvalidOperationException("禁止在系统更新、销毁通知或命令回放期间重入 World 更新循环。");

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

        /// <summary>检查是否允许注册系统或变更系统组。</summary>
        internal void ThrowIfUpdateInProgress()
        {
            ThrowIfNotMainThread();
            if (_updateInProgress)
                throw new InvalidOperationException("禁止在系统更新期间注册系统。");
        }

        /// <summary>
        /// 启用或禁用所有组中指定类型的系统。
        /// </summary>
        public void SetSystemEnabled<TSystem>(bool enabled) where TSystem : ISystem
        {
            ThrowIfNotMainThread();
            if (_updateInProgress)
                throw new InvalidOperationException("禁止在系统更新期间启用/禁用系统。");

            SGManager.SetSystemEnabled<TSystem>(enabled);
        }

        /// <summary>
        /// 创建自定义系统组（在呈现组之后运行，每组结束后回放命令缓冲）。
        /// 若系统已初始化/启动，新组会立即执行对应生命周期阶段。
        /// </summary>
        public SystemSchedulerGroup AddSystemGroup(string name)
        {
            ThrowIfNotMainThread();
            if (_updateInProgress)
                throw new InvalidOperationException("禁止在系统更新期间添加系统组。");
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("系统组名不能为空。", nameof(name));

            var group = new SystemSchedulerGroup(name);
            SGManager.AddSystemGroup(group);

            if (_systemsCreated)
            {
                SystemGroupCreateContext createContext = new(this);
                group.OnCreate(ref createContext);
                if (_systemsStarted)
                    group.OnStart();
            }

            return group;
        }
    }
}
