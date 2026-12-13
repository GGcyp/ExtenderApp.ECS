using System.Collections.Concurrent;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Systems.Parallels
{
    /// <summary>
    /// 并行系统工作项提供者基类。 提供者负责维护工作项对象池以及工作项的租用与归还上限配置。
    /// </summary>
    internal abstract class ParallelSystemProvider
    {
        /// <summary>
        /// 工作项池的默认最大容量。
        /// </summary>
        protected const int DefaultMaxWorkItemCount = 100;

        /// <summary>
        /// 工作项池的最大容量，超过该数量的新归还项不会被入队。
        /// </summary>
        protected int MaxWorkItemCount { get; set; }

        /// <summary>
        /// 按系统类型缓存的提供者实例字典。
        /// </summary>
        private static readonly ConcurrentDictionary<Type, ParallelSystemProvider> dict = new();

        /// <summary>
        /// 构造函数
        /// </summary>
        protected ParallelSystemProvider()
        {
            MaxWorkItemCount = DefaultMaxWorkItemCount;
        }

        /// <summary>
        /// 获取指定系统类型对应的提供者实例。
        /// </summary>
        /// <typeparam name="TSystem">系统类型。</typeparam>
        /// <returns>对应的 <see cref="ParallelSystemProvider{T}" /> 实例。</returns>
        public static ParallelSystemProvider<TSystem> Get<TSystem>() where TSystem : struct, IParallelSystem
        {
            return (ParallelSystemProvider<TSystem>)dict.GetOrAdd(typeof(TSystem), _ => new ParallelSystemProvider<TSystem>());
        }
    }

    /// <summary>
    /// 并行系统提供者。 负责维护对应系统类型的工作项对象池，并提供租用与归还接口。
    /// </summary>
    /// <typeparam name="TSystem"></typeparam>
    internal sealed class ParallelSystemProvider<TSystem> : ParallelSystemProvider where TSystem : struct, IParallelSystem
    {
        /// <summary>
        /// 可复用的工作项队列。
        /// </summary>
        private readonly ConcurrentQueue<ParallelSystemWorkItem<TSystem>> _workQueue;

        /// <summary>
        /// 池中当前项数的近似计数（Interlocked 维护，避免 <see cref="ConcurrentQueue{T}.Count"/> 的 O(n) 开销）。
        /// </summary>
        private int _poolCount;

        /// <summary>
        /// 构造函数，创建内部工作项队列。
        /// </summary>
        public ParallelSystemProvider()
        {
            _workQueue = new();
        }

        /// <summary>
        /// 租用一个工作项并用指定查询进行初始化。 若队列中存在已回收的工作项则直接复用，否则创建新的工作项。
        /// </summary>
        /// <param name="query">要处理的实体查询结果。</param>
        /// <param name="updateContext">系统更新上下文。</param>
        /// <returns>初始化好的工作项实例。</returns>
        public ParallelSystemWorkItem<TSystem> Rent(JobEntityQuery query, SystemUpdateContext updateContext, TSystem system = default)
        {
            if (_workQueue.TryDequeue(out var workItem))
            {
                Interlocked.Decrement(ref _poolCount);
                workItem.Init(query, updateContext, system);
                return workItem;
            }

            workItem = new(this);
            workItem.Init(query, updateContext, system);
            return workItem;
        }

        /// <summary>
        /// 将工作项返回到队列中以便后续复用。 若队列已达最大容量则忽略该归还操作。
        /// </summary>
        /// <param name="parallelSystemWorkItem">要归还的工作项。</param>
        internal void Return(ParallelSystemWorkItem<TSystem> parallelSystemWorkItem)
        {
            if (Interlocked.Increment(ref _poolCount) <= MaxWorkItemCount)
            {
                _workQueue.Enqueue(parallelSystemWorkItem);
            }
            else
            {
                Interlocked.Decrement(ref _poolCount);
            }
        }
    }
}
