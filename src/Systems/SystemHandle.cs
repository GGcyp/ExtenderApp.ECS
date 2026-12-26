using ExtenderApp.ECS.Abstract;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 为刚注册的主线程系统配置运行前需要等待的并行作业。
    /// </summary>
    public readonly struct SystemHandle
    {
        /// <summary>
        /// 唯一持有该系统依赖声明的调度上下文。
        /// </summary>
        private readonly SystemSchedulerContext _cache;

        /// <summary>
        /// 绑定注册时创建的调度上下文。
        /// </summary>
        /// <param name="cache">当前系统的调度上下文。</param>
        internal SystemHandle(SystemSchedulerContext cache)
        {
            _cache = cache;
        }

        /// <summary>
        /// 声明本次组更新必须已提交的作业。
        /// </summary>
        /// <typeparam name="TJob">必需作业类型。</typeparam>
        /// <returns>可继续配置的注册句柄。</returns>
        public SystemHandle DependsOn<TJob>() where TJob : struct, IParallelSystem
        {
            _cache.AddDependency(typeof(TJob), true);
            return this;
        }

        /// <summary>
        /// 声明仅在此前已提交时等待的作业。
        /// </summary>
        /// <typeparam name="TJob">可选作业类型。</typeparam>
        /// <returns>可继续配置的注册句柄。</returns>
        public SystemHandle DependsOnIfSubmitted<TJob>() where TJob : struct, IParallelSystem
        {
            _cache.AddDependency(typeof(TJob), false);
            return this;
        }
    }
}
