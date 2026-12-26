using ExtenderApp.ECS.Abstract;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 保存主线程系统的调度配置与作业依赖。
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
        /// 必须已提交的并行作业类型。
        /// </summary>
        internal Type[] RequiredJobs { get; private set; } = [];

        /// <summary>
        /// 已提交时才等待的并行作业类型。
        /// </summary>
        internal Type[] OptionalJobs { get; private set; } = [];

        /// <summary>
        /// 在注册阶段追加作业依赖，同一类型以必需声明为准。
        /// </summary>
        /// <param name="type">并行系统类型。</param>
        /// <param name="required">是否必须提交。</param>
        internal void AddDependency(Type type, bool required)
        {
            if (JobManager != null)
                JobManager.CheckRegistration();
            if (Array.IndexOf(RequiredJobs, type) >= 0)
                return;

            int index = Array.IndexOf(OptionalJobs, type);
            if (required)
            {
                if (index >= 0)
                    OptionalJobs = [.. OptionalJobs.AsSpan(0, index), .. OptionalJobs.AsSpan(index + 1)];
                RequiredJobs = [.. RequiredJobs, type];
            }
            else if (index < 0)
                OptionalJobs = [.. OptionalJobs, type];
        }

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

        /// <summary>
        /// 初始化系统的生命周期状态与静态运行顺序。
        /// </summary>
        /// <param name="name">系统名称。</param>
        /// <param name="jobManager">所属作业管理器。</param>
        /// <param name="config">系统调度配置。</param>
        protected SystemSchedulerContext(string name, ParallelJobManager? jobManager = null, SystemConfig config = default)
        {
            Name = name;
            JobManager = jobManager!;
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
