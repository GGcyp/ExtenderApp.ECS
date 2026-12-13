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
        internal SharedComponentManager SCManager { get; }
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
            SCManager = new();

            ECStorage = new();
            CommandBuffer = new(ECStorage);
            CommandReader = new EntityCommandReader(ECStorage, EManager, AManager, EQManager, this);

            bool parallelWorkers = options.ParallelJobs == WorldParallelJobsMode.PerWorldWorkers;
            PJManager = new ParallelJobManager(parallelWorkers);
            SGManager = new();

            CreationTime = DateTime.UtcNow;
        }

        /// <summary>
        /// 将本段调度中写入命令缓冲的结构变更应用到实体与原型。
        /// </summary>
        internal void PlaybackRecordedCommands()
        {
            CommandReader.ReadCommands();
        }

        internal void ThrowIfNotMainThread()
        {
            if (Environment.CurrentManagedThreadId != OwnerThreadId)
                throw new InvalidOperationException("只能在创建 World 的线程调用该方法。");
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

            PJManager.Dispose();
            base.DisposeManagedResources();
            DestroyListenerManager.Clear();
            SCManager.Dispose();
            AManager.Dispose();
        }
    }
}
