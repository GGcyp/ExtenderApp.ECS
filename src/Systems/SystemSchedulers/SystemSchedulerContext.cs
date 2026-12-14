using ExtenderApp.ECS.Abstract;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 系统缓存抽象基类（框架内部使用）。
    /// </summary>
    internal abstract class SystemSchedulerContext : ISystem
    {
        /// <summary>
        /// 并行作业管理器引用，供子类在需要时调度并行任务。支持在宿主组创建阶段后注入。
        /// </summary>
        protected ParallelJobManager JobManager { get; private set; }

        /// <summary>
        /// 系统名称，用于调试与日志输出。
        /// </summary>
        internal string Name { get; }

        /// <summary>
        /// 系统声明的前置作业屏障标记类型数组：调度组在该系统执行前依次等待各屏障上的并行作业完成。具体数组类型保证 foreach 零分配。
        /// </summary>
        internal Type[] AfterBarriers { get; }

        /// <summary>
        /// 系统声明的屏障提交标记类型数组：调度期与等待声明建立静态依赖边。
        /// </summary>
        internal Type[] ProducesBarriers { get; }

        /// <summary>
        /// 是否允许在 OnUpdate 中直接对 World 进行结构修改。
        /// </summary>
        internal bool DirectStructuralChanges { get; }

        /// <summary>
        /// 本上下文的系统类型，用于解析顺序声明与重复注册校验。
        /// </summary>
        internal abstract Type SystemType { get; }

        /// <summary>
        /// 本系统是否已完成 OnStart（逐系统标记，异常重试时不重复启动）。
        /// </summary>
        internal bool Started { get; set; }

        /// <summary>
        /// 系统启用状态；禁用的系统在更新中跳过。
        /// </summary>
        internal bool Enabled { get; set; }

        /// <summary>
        /// 必须在本系统之前运行的系统类型。
        /// </summary>
        internal Type[] RunBeforeSystems { get; }

        /// <summary>
        /// 必须在本系统之后运行的系统类型。
        /// </summary>
        internal Type[] RunAfterSystems { get; }

        protected SystemSchedulerContext(string name, ParallelJobManager? jobManager = null, SystemConfig config = default)
        {
            Name = name;
            JobManager = jobManager!;
            AfterBarriers = config.AfterBarriers is null ? Array.Empty<Type>() : (Type[])config.AfterBarriers.Clone();
            ProducesBarriers = config.ProducesBarriers is null ? Array.Empty<Type>() : (Type[])config.ProducesBarriers.Clone();
            DirectStructuralChanges = config.DirectStructuralChanges;
            Enabled = true;
            RunBeforeSystems = config.RunBeforeSystems is null ? Array.Empty<Type>() : (Type[])config.RunBeforeSystems.Clone();
            RunAfterSystems = config.RunAfterSystems is null ? Array.Empty<Type>() : (Type[])config.RunAfterSystems.Clone();
        }

        /// <summary>
        /// 在宿主组的 OnCreate 阶段注入实际的 <see cref="ParallelJobManager" /> 实例。
        /// </summary>
        internal void SetJobManager(ParallelJobManager jobManager) => JobManager = jobManager;

        public void OnCreate(ref SystemCreateContext createContext)
            => OnCreateProtected(ref createContext);

        public void OnStart()
            => OnStartProtected();

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => OnUpdateProtected(ref updateContext);

        public void OnStop()
            => OnStopProtected();

        public void OnDestroy()
            => OnDestroyProtected();

        protected abstract void OnCreateProtected(ref SystemCreateContext createContext);

        protected abstract void OnStartProtected();

        protected abstract void OnUpdateProtected(ref SystemUpdateContext updateContext);

        protected abstract void OnStopProtected();

        protected abstract void OnDestroyProtected();
    }

    /// <summary>
    /// 泛型系统缓存：为某个具体的值类型系统提供缓存与生命周期委托。
    /// </summary>
    internal sealed class SystemSchedulerContext<TSystem> : SystemSchedulerContext where TSystem : ISystem
    {
        private TSystem _system;

        /// <summary>
        /// 本上下文的系统类型。
        /// </summary>
        internal override Type SystemType => typeof(TSystem);

        public SystemSchedulerContext(in TSystem system) : this(system, typeof(TSystem).Name, null, default(SystemConfig))
        {
        }

        public SystemSchedulerContext(in TSystem system, string name) : this(system, name, null, default(SystemConfig))
        {
        }

        public SystemSchedulerContext(in TSystem system, ParallelJobManager? jobManager) : this(system, typeof(TSystem).Name, jobManager, default(SystemConfig))
        {
        }

        public SystemSchedulerContext(in TSystem system, string name, ParallelJobManager? jobManager, Type[]? afterBarriers)
            : this(system, name, jobManager, new SystemConfig { AfterBarriers = afterBarriers })
        {
        }

        public SystemSchedulerContext(in TSystem system, string name, ParallelJobManager? jobManager, SystemConfig config) : base(name, jobManager, config)
            => _system = system;

        protected override void OnCreateProtected(ref SystemCreateContext createContext)
            => _system.OnCreate(ref createContext);

        protected override void OnDestroyProtected()
            => _system.OnDestroy();

        protected override void OnStartProtected()
            => _system.OnStart();

        protected override void OnStopProtected()
            => _system.OnStop();

        protected override void OnUpdateProtected(ref SystemUpdateContext updateContext)
            => _system.OnUpdate(ref updateContext);
    }
}
