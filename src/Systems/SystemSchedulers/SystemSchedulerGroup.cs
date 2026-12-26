using ExtenderApp.ECS.Abstract;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 系统调度组（主线程管理层）：
    /// - 负责系统注册与生命周期管理；
    /// - 每帧由主线程提交任务到并行调度器；
    /// - 并在主线程等待本帧完成后再继续后续流程。
    /// </summary>
    public sealed class SystemSchedulerGroup : BaseSystemGroup
    {
        /// <summary>
        /// 系统调度上下文列表
        /// </summary>
        private readonly List<SystemSchedulerContext> _groups;

        /// <summary>
        /// 拓扑排序后的系统运行顺序，注册变化时重建。
        /// </summary>
        private SystemSchedulerContext[] _orderedGroups = Array.Empty<SystemSchedulerContext>();

        /// <summary>
        /// 并行作业调度器
        /// </summary>
        private ParallelJobManager parallelScheduler;

        /// <summary>
        /// 世界对象
        /// </summary>
        private World world;

        /// <summary>
        /// 调度组名称
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 组是否已启动（OnStart 完成）。
        /// </summary>
        private bool _started;

        /// <summary>
        /// 构造函数，初始化调度组名称
        /// </summary>
        /// <param name="name">调度组名称</param>
        public SystemSchedulerGroup(string name)
        {
            _groups = new();
            parallelScheduler = default!;
            world = default!;
            Name = name;
        }

        /// <summary>
        /// 添加系统到调度组（框架内部：接受已构建的调度上下文）。
        /// </summary>
        /// <param name="system">系统调度上下文</param>
        internal void AddSystem(SystemSchedulerContext system)
        {
            world?.ThrowIfUpdateInProgress();
            if (world is null)
            {
                _groups.Add(system);
                return;
            }

            // 运行期注册：先校验顺序，再执行生命周期；任一失败完整回滚（移除并重建顺序，已创建的系统做 OnDestroy 补偿）。
            _groups.Add(system);
            bool created = false;
            try
            {
                RebuildOrder();
                system.SetJobManager(parallelScheduler);
                SystemCreateContext systemCreateContext = new(world);
                system.OnCreate(ref systemCreateContext);
                created = true;
                if (_started)
                {
                    system.OnStart();
                    system.Started = true;
                }
            }
            catch
            {
                _groups.RemoveAt(_groups.Count - 1);
                RebuildOrder();
                if (created)
                    system.OnDestroy();
                throw;
            }
        }

        /// <summary>
        /// 按完整调度配置向本组注册系统（供自定义系统组使用）。
        /// </summary>
        /// <typeparam name="TSystem">注册的主线程系统类型。</typeparam>
        /// <param name="config">系统调度配置。</param>
        /// <returns>可继续配置依赖的系统句柄。</returns>
        public SystemHandle AddSystem<TSystem>(in SystemConfig config = default) where TSystem : ISystem, new()
        {
            var context = new SystemSchedulerContext<TSystem>(new TSystem(), typeof(TSystem).Name, null, config);
            AddSystem(context);
            return new SystemHandle(context);
        }

        /// <summary>
        /// 调度组创建时调用，初始化所有系统
        /// </summary>
        /// <param name="createContext">系统组创建上下文</param>
        public override void OnCreate(ref SystemGroupCreateContext createContext)
        {
            RebuildOrder();

            SystemCreateContext systemCreateContext = new(createContext.CurrentWorld);
            foreach (var group in _groups)
            {
                group.OnCreate(ref systemCreateContext);
            }

            world = createContext.CurrentWorld;
            parallelScheduler = world.PJManager;
            foreach (var group in _groups)
            {
                group.SetJobManager(parallelScheduler);
            }

        }

        /// <summary>
        /// 调度组开始时调用
        /// </summary>
        public override void OnStart()
        {
            foreach (var group in _groups)
            {
                if (!group.Started)
                {
                    group.OnStart();
                    group.Started = true;
                }
            }

            _started = true;
        }

        /// <summary>
        /// 执行已启用的系统，等待作业完成并汇总系统和作业错误。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public override void OnUpdate(ref SystemGroupUpdateContext updateContext)
        {
            parallelScheduler.BeginGroup();
            try
            {
                RunSystems(ref updateContext);
            }
            finally
            {
                parallelScheduler.EndGroup();
            }
        }

        /// <summary>
        /// 按组内顺序等待并执行消费者，在组末统一排空批次。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        private void RunSystems(ref SystemGroupUpdateContext updateContext)
        {
            SystemUpdateContext systemUpdateContext = new(world.WCManager,
                world.EQManager,
                world.CommandBuffer,
                parallelScheduler,
                world.EManager,
                world,
                updateContext.DeltaTime,
                updateContext.Time,
                updateContext.FrameIndex,
                updateContext.FixedTime,
                updateContext.FixedTick,
                updateContext.Alpha);

            List<Exception>? exceptions = null;
            foreach (var group in _orderedGroups)
            {
                if (world.IsDisposed || parallelScheduler.HasTimedOut)
                    break;
                if (!group.Enabled)
                    continue;

                try
                {
                    if (group.RequiredJobs.Length != 0 || group.OptionalJobs.Length != 0)
                        parallelScheduler.WaitForSystems(group.RequiredJobs, group.OptionalJobs);
                    if (group.DirectStructuralChanges)
                        parallelScheduler.WaitUntilJobsCompleted();
                }
                catch (Exception ex)
                {
                    if (!parallelScheduler.CaptureJobFailure(ex))
                        (exceptions ??= new()).Add(ex);
                    if (parallelScheduler.HasTimedOut || world.Options.OnSystemException == SystemExceptionPolicy.FaultWorld)
                        world.SetFaulted();
                    break;
                }

                if (group.DirectStructuralChanges)
                    world.SetDirectStructuralChangesAllowed(true);

                try
                {
                    group.OnUpdate(ref systemUpdateContext);
                }
                catch (Exception ex)
                {
                    if (!parallelScheduler.CaptureJobFailure(ex))
                        (exceptions ??= new()).Add(ex);
                    if (parallelScheduler.HasTimedOut || world.Options.OnSystemException == SystemExceptionPolicy.FaultWorld)
                    {
                        world.SetFaulted();
                        break;
                    }
                }
                finally
                {
                    world.SetDirectStructuralChangesAllowed(false);
                }
            }

            if (parallelScheduler.HasTimedOut)
            {
                world.SetFaulted();
                if (exceptions is null)
                    exceptions = new() { new TimeoutException("并行作业等待已超时，世界暂停更新。") };
            }

            Exception? jobException = null;
            if (!parallelScheduler.HasTimedOut && !world.IsDisposed)
            {
                try
                {
                    parallelScheduler.WaitUntilJobsCompleted();
                }
                catch (Exception ex)
                {
                    jobException = ex;
                }
            }

            if (jobException is not null)
            {
                if (!parallelScheduler.CaptureJobFailure(jobException))
                    (exceptions ??= new()).Add(jobException);
                if (parallelScheduler.HasTimedOut || world.Options.OnSystemException == SystemExceptionPolicy.FaultWorld)
                    world.SetFaulted();
            }

            parallelScheduler.CollectJobFailures(ref exceptions);
            if (exceptions is not null)
                throw new AggregateException($"系统组“{Name}”本次更新有 {exceptions.Count} 个异常（系统或并行作业）。", exceptions);
        }

        /// <summary>
        /// 调度组停止时调用
        /// </summary>
        public override void OnStop()
        {
            foreach (var group in _groups)
            {
                if (group.Started)
                {
                    group.OnStop();
                    group.Started = false;
                }
            }

            _started = false;
        }

        /// <summary>
        /// 调度组销毁时调用
        /// </summary>
        public override void OnDestroy()
        {
            foreach (var group in _groups)
            {
                group.OnDestroy();
            }
        }

        /// <summary>
        /// 按系统类型查找并设置启用状态；找到返回 true。
        /// </summary>
        internal bool TrySetSystemEnabled(Type systemType, bool enabled)
        {
            foreach (var group in _groups)
            {
                if (group.SystemType == systemType)
                {
                    group.Enabled = enabled;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 校验顺序声明并重建拓扑排序结果：重复注册、引用缺失与依赖环均抛出异常。
        /// </summary>
        private void RebuildOrder()
        {
            int count = _groups.Count;
            var ordered = new SystemSchedulerContext[count];
            if (count == 0)
            {
                _orderedGroups = ordered;
                return;
            }

            var typeToIndex = new Dictionary<Type, int>(count);
            for (int i = 0; i < count; i++)
            {
                Type systemType = _groups[i].SystemType;
                if (!typeToIndex.TryAdd(systemType, i))
                    throw new InvalidOperationException($"系统组“{Name}”重复注册了系统类型 {systemType.Name}，顺序声明会因此产生歧义。");
            }

            var outEdges = new List<int>[count];
            var inDegree = new int[count];
            for (int i = 0; i < count; i++)
                outEdges[i] = new List<int>();

            void AddEdge(int from, int to)
            {
                outEdges[from].Add(to);
                inDegree[to]++;
            }

            for (int i = 0; i < count; i++)
            {
                SystemSchedulerContext context = _groups[i];
                foreach (var type in context.RunBeforeSystems)
                {
                    if (!typeToIndex.TryGetValue(type, out int other))
                        throw new InvalidOperationException($"系统“{context.Name}”声明的 RunBeforeSystems 类型 {type.Name} 未注册到系统组“{Name}”。");

                    AddEdge(other, i);
                }

                foreach (var type in context.RunAfterSystems)
                {
                    if (!typeToIndex.TryGetValue(type, out int other))
                        throw new InvalidOperationException($"系统“{context.Name}”声明的 RunAfterSystems 类型 {type.Name} 未注册到系统组“{Name}”。");

                    AddEdge(i, other);
                }
            }

            var queue = new PriorityQueue<int, (bool Normal, int Order)>();
            for (int i = 0; i < count; i++)
            {
                if (inDegree[i] == 0)
                    queue.Enqueue(i, (!_groups[i].DirectStructuralChanges, i));
            }

            int sorted = 0;
            while (queue.TryDequeue(out int index, out _))
            {
                ordered[sorted++] = _groups[index];
                foreach (int next in outEdges[index])
                {
                    if (--inDegree[next] == 0)
                        queue.Enqueue(next, (!_groups[next].DirectStructuralChanges, next));
                }
            }

            if (sorted != count)
                throw new InvalidOperationException($"系统组“{Name}”存在循环依赖：{FindCyclePath(outEdges, inDegree, count)}。");

            _orderedGroups = ordered;
        }

        /// <summary>
        /// 在未完成拓扑排序的子图中找出一条依赖环，返回形如 A → B → C → A 的路径。
        /// </summary>
        private string FindCyclePath(List<int>[] outEdges, int[] inDegree, int count)
        {
            int cycleAnchor = -1;
            var path = new List<int>();
            var onPath = new bool[count];
            var done = new bool[count];

            bool Search(int node)
            {
                if (onPath[node])
                {
                    cycleAnchor = node;
                    return true;
                }

                if (done[node])
                    return false;

                onPath[node] = true;
                path.Add(node);
                foreach (int next in outEdges[node])
                {
                    if (inDegree[next] > 0 && Search(next))
                        return true;
                }

                path.RemoveAt(path.Count - 1);
                onPath[node] = false;
                done[node] = true;
                return false;
            }

            for (int i = 0; i < count; i++)
            {
                if (inDegree[i] == 0)
                    continue;

                if (Search(i))
                    break;
            }

            int begin = path.IndexOf(cycleAnchor);
            var names = new string[path.Count - begin + 1];
            for (int i = begin; i < path.Count; i++)
                names[i - begin] = _groups[path[i]].Name;

            names[^1] = _groups[path[begin]].Name;
            return string.Join(" → ", names);
        }
    }
}
