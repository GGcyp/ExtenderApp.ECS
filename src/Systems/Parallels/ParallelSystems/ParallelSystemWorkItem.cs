using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Systems.Parallels
{
    /// <summary>
    /// 并行系统工作项。 用于在并行作业中持有系统实例和查询结果，并在线程池中执行系统更新。
    /// </summary>
    /// <typeparam name="TSystem">实现 <see cref="IParallelSystem" /> 的系统类型。</typeparam>
    internal sealed class ParallelSystemWorkItem<TSystem> : ParallelJobWorkItem where TSystem : struct, IParallelSystem
    {
        /// <summary>
        /// 提供者引用，用于将工作项返回到池中。
        /// </summary>
        private readonly ParallelSystemProvider<TSystem> _provider;

        /// <summary>
        /// 本次作业要执行的系统实例（由调度方传入，可为 default）。
        /// </summary>
        private TSystem system;

        /// <summary>
        /// 当前工作项持有的实体查询结果。
        /// </summary>
        private JobEntityQuery query;

        /// <summary>
        /// 当前工作项持有的系统更新上下文，包含 deltaTime 和其他可能的系统更新相关信息。
        /// </summary>
        private SystemUpdateContext updateContext;

        /// <summary>
        /// 构造函数，创建一个新的工作项并保存提供者引用。
        /// </summary>
        /// <param name="provider">工作项提供者。</param>
        public ParallelSystemWorkItem(ParallelSystemProvider<TSystem> provider)
        {
            _provider = provider;
        }

        /// <summary>
        /// 初始化工作项以便执行。
        /// </summary>
        /// <param name="query">要处理的实体查询结果。</param>
        internal void Init(JobEntityQuery query, SystemUpdateContext updateContext, TSystem system)
        {
            this.query = query;
            this.updateContext = updateContext;
            this.system = system;
        }

        /// <summary>
        /// 在工作线程上执行系统的更新逻辑。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public override void Execute()
        {
            system.OnUpdate(query, ref updateContext);
        }

        /// <summary>
        /// 将工作项返回到提供者池中以便复用；清空对查询、上下文与系统的引用，避免静态池间接持有 World 引用导致其永不回收。
        /// </summary>
        public override void Return()
        {
            query = default;
            updateContext = default;
            system = default;
            _provider.Return(this);
        }
    }
}
