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
            Options = options;
            Name = name;
            OwnerThreadId = Environment.CurrentManagedThreadId;
            DestroyListenerManager = new();
            EManager = new(DestroyListenerManager, OwnerThreadId);
            SVManager = new();

            ArchetypeRepository = new();
            AManager = new(ArchetypeRepository, SVManager);
            EQManager = new(ArchetypeRepository, SVManager);
            WCManager = new();

            ECStorage = new();
            CommandBuffer = new(ECStorage);
            CommandReader = new EntityCommandReader(ECStorage, EManager, AManager, EQManager, this);

            PJManager = new ParallelJobManager(options.ParallelJobs, options.ParallelScheduling, options.JobTimeoutMs);
            SGManager = new();

            CreationTime = DateTime.UtcNow;
        }

        /// <summary>
        /// 将本段调度中写入命令缓冲的结构变更应用到实体与原型。 回放要求所有并行作业已完成（命令缓冲的并发写入方已停止），否则抛出异常。
        /// </summary>
        internal void PlaybackRecordedCommands()
        {
            if (PJManager.OutstandingJobs != 0)
                throw new InvalidOperationException("存在未完成的并行作业，禁止回放命令缓冲。请先等待并行作业全部完成。");

            _directStructuralChangeAllowed = true;
            try
            {
                CommandReader.ReadCommands();
            }
            finally
            {
                _directStructuralChangeAllowed = false;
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
        /// 清除故障状态（FaultWorld 策略），使世界可继续更新。
        /// </summary>
        public void ResetAfterFault()
        {
            ThrowIfNotMainThread();
            _faulted = false;
        }

        protected override void DisposeManagedResources()
        {
            if (_systemsStarted)
            {
                SGManager.OnStop();
                _systemsStarted = false;
            }

            if (_systemsCreated)
            {
                SGManager.OnDestroy();
                _systemsCreated = false;
            }

            try
            {
                // 先排空在途并行作业再释放调度器，避免遗留作业完成后触碰已释放的完成事件。
                PJManager.WaitUntilJobsCompleted();
            }
            catch (Exception ex)
            {
                // 销毁路径不因排空失败（超时或作业异常）阻断释放流程；剩余作业的完成回调对已释放事件容错。
                System.Diagnostics.Debug.WriteLine($"World“{Name}”销毁时排空并行作业失败：{ex}");
            }

            PJManager.Dispose();
            base.DisposeManagedResources();
            DestroyListenerManager.Clear();
            WCManager.Dispose();
            AManager.Dispose();
        }
    }
}
