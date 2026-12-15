using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Commands;
using ExtenderApp.ECS.Components;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using ExtenderApp.ECS.Worlds;

namespace ExtenderApp.ECS
{
    public partial class World : DisposableObject
    {
        private const string DefaultWorldName = "DefaultWorld";
        internal DateTime CreationTime { get; }

        internal EntityManager EManager { get; }

        /// <summary>当前世界的实体结构修改入口。</summary>
        internal EntityStructuralChanger Structure { get; }
        internal EntityDestroyListenerManager DestroyListenerManager { get; }
        internal ArchetypeManager AManager { get; }
        internal StructureVersionManager SVManager { get; }
        internal EntityQueryManager EQManager { get; }
        internal WorldComponentManager WCManager { get; }
        internal EntityCommandStorage ECStorage { get; }
        internal ArchetypeRepository ArchetypeRepository { get; }
        internal ParallelJobManager PJManager { get; }
        internal SystemGroupManager SGManager { get; }

        /// <summary>
        /// 主线程命令回放器：将 <see cref="CommandBuffer" /> 中已记录的结构变更应用到实体/原型。
        /// </summary>
        internal EntityCommandReader CommandReader { get; }

        public EntityCommandBuffer CommandBuffer { get; }

        public string Name { get; }

        /// <summary>
        /// 创建本 World 的线程 Id：World 与 <see cref="Abstract.SystemUpdateContext" /> 相关 API 仅允许在该线程调用。
        /// </summary>
        internal int OwnerThreadId { get; }

        /// <summary>
        /// 构造时使用的选项（并行策略等）。
        /// </summary>
        public WorldOptions Options { get; }

        public World() : this(DefaultWorldName, null)
        {
        }

        public World(string name) : this(name, null)
        {
        }

        public World(WorldOptions? options) : this(DefaultWorldName, options)
        {
        }

        public World(string name, WorldOptions? options)
        {
            options ??= WorldOptions.Default;
            if (!float.IsFinite(options.FixedDeltaTime) || options.FixedDeltaTime <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), $"FixedDeltaTime 必须为正数，当前值 {options.FixedDeltaTime}。");

            if (options.MaxFixedStepsPerTick <= 0)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxFixedStepsPerTick 必须为正数。");
            if (options.JobTimeoutMs < 0)
                throw new ArgumentOutOfRangeException(nameof(options), "JobTimeoutMs 必须为非负数。");

            Options = options;
            Name = name;
            OwnerThreadId = Environment.CurrentManagedThreadId;
            DestroyListenerManager = new();
            EManager = new(OwnerThreadId);
            Structure = new(this);
            SVManager = new();

            ArchetypeRepository = new();
            AManager = new(ArchetypeRepository, SVManager);
            EQManager = new(ArchetypeRepository, SVManager);
            WCManager = new();

            ECStorage = new(ArchetypeRepository);
            CommandBuffer = new(ECStorage);
            CommandReader = new EntityCommandReader(this);

            PJManager = new ParallelJobManager(options.ParallelJobs, options.ParallelScheduling, options.JobTimeoutMs);
            SGManager = new();

            CreationTime = DateTime.UtcNow;
        }

        /// <summary>
        /// 将本段调度中写入命令缓冲的结构变更应用到实体与原型。 回放要求所有并行作业已完成（命令缓冲的并发写入方已停止），否则抛出异常。
        /// </summary>
        internal void PlaybackRecordedCommands()
        {
            ThrowIfNotMainThread();
            ThrowIfDisposed();
            if (ParallelJobManager.IsExecuting || PJManager.OutstandingJobs != 0 || PJManager.HasTimedOut)
                throw new InvalidOperationException("并行作业尚未安全结束，禁止回放命令缓冲。");
            if (Structure.IsDestroying)
                throw new InvalidOperationException("禁止在实体销毁期间回放命令缓冲。");

            bool previous = _directStructuralChangeAllowed;
            _directStructuralChangeAllowed = true;
            try
            {
                CommandReader.ReadCommands();
            }
            finally
            {
                _directStructuralChangeAllowed = previous;
            }
        }

        internal void ThrowIfNotMainThread()
        {
            if (Environment.CurrentManagedThreadId != OwnerThreadId)
                throw new InvalidOperationException("只能在创建 World 的线程调用该方法。");
        }

        /// <summary>
        /// 校验当前线程为主线程，且系统更新阶段允许直接结构修改。
        /// </summary>
        internal void ThrowIfStructuralChangeForbidden()
        {
            ThrowIfNotMainThread();
            ThrowIfDisposed();
            if (ParallelJobManager.IsExecuting || PJManager.OutstandingJobs != 0 || PJManager.HasTimedOut)
                throw new InvalidOperationException("并行作业尚未安全结束，禁止直接修改世界结构。");
            if (_updateInProgress && !_directStructuralChangeAllowed)
                throw new InvalidOperationException("当前系统未声明直接结构修改（SystemConfig.DirectStructuralChanges）。请改用 CommandBuffer 延迟修改，或在注册系统时声明该权限。");
        }

        /// <summary>
        /// 设置当前更新是否允许直接结构修改（调度器在运行每个系统前后调用）。
        /// </summary>
        internal void SetDirectStructuralChangesAllowed(bool allowed)
            => _directStructuralChangeAllowed = allowed;

        /// <summary>
        /// 世界故障标志：FaultWorld 策略下系统异常后置位，后续更新入口抛出，直到 <see cref="ResetAfterFault" />。
        /// </summary>
        private volatile bool _faulted;

        internal void SetFaulted() => _faulted = true;

        /// <summary>
        /// 恢复发生故障的世界。等待超时后需先排空作业并回放未处理的命令。
        /// </summary>
        public void ResetAfterFault()
        {
            ThrowIfNotMainThread();
            ThrowIfDisposed();
            if (_updateInProgress || ParallelJobManager.IsExecuting || Structure.IsDestroying || CommandReader.IsPlaying)
                throw new InvalidOperationException("系统更新、作业执行、实体销毁或命令回放期间禁止恢复世界。");
            if (PJManager.HasTimedOut)
            {
                PJManager.RecoverAfterTimeout();
                PlaybackRecordedCommands();
            }
            _faulted = false;
        }

        private Exception? _disposeJobError;

        /// <summary>等待并行作业退出后才允许释放世界。超时时保留资源并允许重试。</summary>
        protected override void PrepareDispose()
        {
            if (ParallelJobManager.IsExecuting)
                throw new InvalidOperationException("不能在并行作业内释放世界。");
            if (Structure.IsDestroying || CommandReader.IsPlaying)
                throw new InvalidOperationException("实体销毁或命令回放期间不能释放世界。");
            try
            {
                PJManager.WaitUntilJobsCompleted();
            }
            catch (Exception ex) when (PJManager.OutstandingJobs == 0)
            {
                _disposeJobError = ex;
            }
        }

        /// <summary>停止系统并释放世界拥有的资源，回调异常在清理后统一报告。</summary>
        protected override void DisposeManagedResources()
        {
            List<Exception>? errors = _disposeJobError is null ? null : new() { _disposeJobError };
            _disposeJobError = null;
            if (_systemsStarted)
            {
                Release(SGManager.OnStop);
                _systemsStarted = false;
            }
            if (_systemsCreated)
            {
                Release(SGManager.OnDestroy);
                _systemsCreated = false;
            }

            Release(PJManager.Dispose);
            Release(ECStorage.Dispose);
            DestroyListenerManager.Clear();
            Release(WCManager.Dispose);
            Release(AManager.Dispose);
            base.DisposeManagedResources();
            if (errors is not null)
                throw new AggregateException($"释放世界“{Name}”期间发生异常。", errors);

            void Release(Action cleanup)
            {
                try
                {
                    cleanup();
                }
                catch (Exception ex)
                {
                    (errors ??= new()).Add(ex);
                }
            }
        }
    }
}
