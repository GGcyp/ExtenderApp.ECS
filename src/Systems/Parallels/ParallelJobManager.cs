using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 按显式批次依赖调度当前世界的作业，管理工作线程、结果和等待周期。
    /// </summary>
    internal sealed class ParallelJobManager : DisposableObject
    {
        /// <summary>
        /// 当前线程是否正在执行作业回调。
        /// </summary>
        [ThreadStatic]
        private static bool _executing;

        /// <summary>
        /// 当前线程是否位于并行作业中。
        /// </summary>
        internal static bool IsExecuting => _executing;

        /// <summary>
        /// 按提交顺序复用批次，锁定此列表以同步依赖登记、完成与等待。
        /// </summary>
        private readonly List<ParallelJobBatch> _batches = new();

        /// <summary>
        /// 本次更新已发布的批次数。
        /// </summary>
        private int _count;

        /// <summary>
        /// 是否处于系统组的更新周期。
        /// </summary>
        private bool _active;

        /// <summary>
        /// 是否启用工作线程。
        /// </summary>
        private readonly bool _workersEnabled;

        /// <summary>
        /// 负责登记作业的世界创建线程。
        /// </summary>
        private readonly int _ownerThreadId;

        /// <summary>
        /// 同步模式下每次提交都等待本批完成。
        /// </summary>
        internal bool WaitForEachSubmission { get; }

        /// <summary>
        /// 是否使用进程级共享线程池。
        /// </summary>
        private readonly bool _useSharedPool;

        /// <summary>
        /// 单次等待的超时毫秒数，零表示无限期。
        /// </summary>
        private readonly int _jobTimeoutMs;

        /// <summary>
        /// 独立工作线程使用的就绪分片通道。
        /// </summary>
        private readonly Channel<ParallelJobWorkItem>? _workItemChannel;

        /// <summary>
        /// 独立工作线程任务。
        /// </summary>
        private readonly ConcurrentBag<Task>? _workerTasks;

        /// <summary>
        /// 停止独立工作线程的取消源。
        /// </summary>
        private readonly CancellationTokenSource? _cts;

        /// <summary>
        /// 可用工作线程数。
        /// </summary>
        private readonly int _workerCount;

        /// <summary>
        /// 独立工作线程循环自身的异常。
        /// </summary>
        private Exception? _firstJobException;

        /// <summary>
        /// 包含等待前置在内的未完成批次数。
        /// </summary>
        private int _outstandingJobs;

        /// <summary>
        /// 上一次等待是否超时且尚未恢复。
        /// </summary>
        internal bool HasTimedOut { get; private set; }

        public bool WorkersEnabled => _workersEnabled;
        public int WorkerCount => _workerCount;
        public int OutstandingJobs => Volatile.Read(ref _outstandingJobs);

        /// <summary>
        /// 创建世界的作业调度器。
        /// </summary>
        /// <param name="mode">工作线程模式。</param>
        /// <param name="schedulingMode">作业调度策略。</param>
        /// <param name="jobTimeoutMs">等待超时毫秒数。</param>
        public ParallelJobManager(
            WorldParallelJobsMode mode = WorldParallelJobsMode.GlobalSharedWorkers,
            WorldParallelSchedulingMode schedulingMode = WorldParallelSchedulingMode.SafeSynchronous,
            int jobTimeoutMs = 60_000)
        {
            _workersEnabled = mode != WorldParallelJobsMode.Disabled;
            _ownerThreadId = Environment.CurrentManagedThreadId;
            WaitForEachSubmission = schedulingMode == WorldParallelSchedulingMode.SafeSynchronous;
            _jobTimeoutMs = jobTimeoutMs;
            if (!_workersEnabled)
                return;

            _useSharedPool = mode == WorldParallelJobsMode.GlobalSharedWorkers;

            if (_useSharedPool)
            {
                _workerCount = GlobalWorkerPool.WorkerCount;
                return;
            }

            _cts = new();
            _workerTasks = new();
            _workItemChannel = Channel.CreateUnbounded<ParallelJobWorkItem>(new()
            {
                SingleWriter = false,
                SingleReader = false,
                AllowSynchronousContinuations = false,
            });

            int workerCount = Math.Max(1, Settings.MaxParallelProcessorCount);
            _workerCount = workerCount;
            for (int i = 0; i < workerCount; i++)
                CreateNewWorker();
        }

        /// <summary>
        /// 启动一个仅供当前 World 使用的后台作业，并保留其任务供销毁时等待。
        /// </summary>
        private void CreateNewWorker()
        {
            var workerTask = Task.Factory.StartNew(
                WorkerLoop,
                _cts!.Token,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                TaskScheduler.Default).Unwrap();

            _workerTasks!.Add(workerTask);
        }

        /// <summary>
        /// 从独立世界的通道取作业，取消或关闭通道时退出。
        /// </summary>
        /// <returns>工作线程循环的完成任务。</returns>
        private async Task WorkerLoop()
        {
            var reader = _workItemChannel!.Reader;
            var ct = _cts!.Token;

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (!await reader.WaitToReadAsync(ct).ConfigureAwait(false))
                        break;

                    while (reader.TryRead(out var task))
                        ExecuteWorkItem(task);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // 作业异常已在 ExecuteWorkItem 中记录，此处仅兜底 Channel 基础设施异常。
                Interlocked.CompareExchange(ref _firstJobException, ex, null);
            }
        }

        #region 更新周期

        /// <summary>
        /// 限制系统依赖配置只能在世界主线程的更新周期之外执行。
        /// </summary>
        internal void CheckRegistration()
        {
            ThrowIfDisposed();
            if (_active || IsExecuting || Environment.CurrentManagedThreadId != _ownerThreadId)
                throw new InvalidOperationException("只能在系统组更新之外由世界创建线程配置依赖。");
        }

        /// <summary>
        /// 当前系统组的句柄版本，退出组更新时递增。
        /// </summary>
        private long _version;

        /// <summary>
        /// 读取当前系统组的版本，供句柄绑定和状态查询使用。
        /// </summary>
        internal long Version => Volatile.Read(ref _version);

        /// <summary>
        /// 开始本次组更新，允许主线程登记批次。
        /// </summary>
        internal void BeginGroup() => _active = true;

        /// <summary>
        /// 使本次组更新的句柄失效，超时未排空时延迟清理。
        /// </summary>
        internal void EndGroup()
        {
            lock (_batches)
            {
                _active = false;
                Interlocked.Increment(ref _version);
                if (!HasTimedOut || IsDisposed)
                    ReleaseResults();
            }
        }

        /// <summary>
        /// 清除本轮批次结果，世界存续时保留批次供下一轮复用。
        /// </summary>
        private void ReleaseResults()
        {
            if (IsDisposed)
                _batches.Clear();
            else
                for (int i = 0; i < _count; i++)
                    _batches[i].Reset();
            _count = 0;
        }

        /// <summary>
        /// 等待超时遗留的批次全部完成，再允许下一次更新。
        /// </summary>
        internal void RecoverAfterTimeout()
        {
            WaitUntilJobsCompleted();
            ReleaseResults();
            HasTimedOut = false;
        }

        /// <summary>
        /// 检查当前线程、更新周期和调度器状态。
        /// </summary>
        internal void CheckSubmission()
        {
            ThrowIfDisposed();
            if (IsExecuting || Environment.CurrentManagedThreadId != _ownerThreadId)
                throw new InvalidOperationException("只能在世界创建线程上提交或等待作业，禁止在作业内嵌套调用。");
            if (!_active || HasTimedOut)
                throw new InvalidOperationException("当前不在可提交作业的系统组更新周期内。");
        }

        /// <summary>
        /// 检查句柄归属和有效期。
        /// </summary>
        /// <param name="handle">待检查的句柄。</param>
        private void Validate(JobHandle handle)
        {
            if (handle.Batch == null || handle.Batch.Manager != this)
                throw new ArgumentException("作业句柄无效或属于其他世界。", nameof(handle));
            if (handle.Version != Version)
                throw new InvalidOperationException("作业句柄已过期。");
        }

        /// <summary>
        /// 读取有效句柄的完成状态。
        /// </summary>
        /// <param name="handle">本世界的作业句柄。</param>
        /// <returns>批次当前的完成状态。</returns>
        internal int GetStatus(JobHandle handle)
        {
            ThrowIfDisposed();
            // 先取状态再核对版本，复用后的结果不能交给旧句柄。
            int status = handle.Batch.Status;
            Validate(handle);
            return status;
        }

        #endregion

        #region 依赖登记

        /// <summary>
        /// 校验所有前置并准备尚未发布的批次。
        /// </summary>
        /// <param name="type">作业类型，组合依赖时为空。</param>
        /// <param name="dependencies">本次提交依赖的句柄。</param>
        /// <returns>可填充分片的批次。</returns>
        internal ParallelJobBatch Prepare(Type? type, ReadOnlySpan<JobHandle> dependencies)
        {
            foreach (var handle in dependencies)
                Validate(handle);

            if (_count == _batches.Count)
                _batches.Add(new ParallelJobBatch(this, _count));
            var batch = _batches[_count];
            batch.JobType = type;
            return batch;
        }

        /// <summary>
        /// 登记前置关系，已完成的前置直接交付结果。
        /// </summary>
        /// <param name="batch">本次提交的后继。</param>
        /// <param name="source">前置批次。</param>
        private static void Link(ParallelJobBatch batch, ParallelJobBatch source)
        {
            if (source.Status != 0)
            {
                batch.InheritErrors(source);
                return;
            }

            var successors = source.Successors;
            if (successors.Count != 0 && successors[^1] == batch)
                return;

            successors.Add(batch);
            batch.Pending++;
        }

        /// <summary>
        /// 发布批次并启动无需等待的分片。调用时持有批次锁。
        /// </summary>
        /// <param name="batch">已登记完全部依赖的批次。</param>
        /// <returns>当前更新内有效的句柄。</returns>
        private JobHandle Publish(ParallelJobBatch batch)
        {
            _count++;
            _outstandingJobs++;
            if (batch.Pending == 0)
                Activate(batch);
            return new JobHandle(batch);
        }

        /// <summary>
        /// 原子登记前置并发布提交。同步模式在返回业务批次前等待完成。
        /// </summary>
        /// <param name="batch">已准备的批次。</param>
        /// <param name="dependencies">已校验的前置句柄。</param>
        /// <returns>本次提交的句柄。</returns>
        internal JobHandle Submit(ParallelJobBatch batch, ReadOnlySpan<JobHandle> dependencies)
        {
            JobHandle handle;
            lock (_batches)
            {
                foreach (var dependency in dependencies)
                    Link(batch, dependency.Batch);
                handle = Publish(batch);
            }
            if (WaitForEachSubmission && batch.JobType != null)
                Wait(batch);
            return handle;
        }

        /// <summary>
        /// 将一组句柄合并为单一完成条件。
        /// </summary>
        /// <param name="dependencies">前置句柄集合。</param>
        /// <returns>组合后的句柄。</returns>
        internal JobHandle Combine(ReadOnlySpan<JobHandle> dependencies)
        {
            if (dependencies.Length == 1)
            {
                Validate(dependencies[0]);
                return dependencies[0];
            }

            return Submit(Prepare(null, dependencies), dependencies);
        }

        /// <summary>
        /// 取得指定类型在调用前提交的所有批次。
        /// </summary>
        /// <param name="type">并行系统类型。</param>
        /// <returns>同类型提交的完成条件。</returns>
        internal JobHandle GetDependency(Type type) => Resolve([type], []);

        /// <summary>
        /// 按注册类型等待全部已提交批次。
        /// </summary>
        /// <param name="required">必须已提交的作业类型。</param>
        /// <param name="optional">仅在提交后等待的类型。</param>
        internal void WaitForSystems(Type[] required, Type[] optional)
        {
            var handle = Resolve(required, optional);
            Wait(handle.Batch);
        }

        /// <summary>
        /// 按本组提交顺序解析类型依赖，先验证全部必需类型再登记关系。
        /// </summary>
        /// <param name="required">必需作业类型。</param>
        /// <param name="optional">可选作业类型。</param>
        /// <returns>已提交批次的组合句柄。</returns>
        private JobHandle Resolve(ReadOnlySpan<Type> required, ReadOnlySpan<Type> optional)
        {
            foreach (var type in required)
            {
                int i = 0;
                while (i < _count && _batches[i].JobType != type)
                    i++;
                if (i == _count)
                    throw new InvalidOperationException($"本次系统组更新尚未提交作业“{type.Name}”。");
            }

            ParallelJobBatch? first = null;
            ParallelJobBatch? combined = null;
            lock (_batches)
            {
                for (int i = 0; i < _count; i++)
                {
                    var source = _batches[i];
                    if (source.JobType is not Type type ||
                        (!required.Contains(type, EqualityComparer<Type>.Default) && !optional.Contains(type, EqualityComparer<Type>.Default)))
                        continue;
                    if (first == null)
                    {
                        first = source;
                        continue;
                    }
                    if (combined == null)
                    {
                        combined = Prepare(null, []);
                        Link(combined, first);
                    }
                    Link(combined, source);
                }
                if (combined != null)
                    return Publish(combined);
                return first != null ? new JobHandle(first) : Publish(Prepare(null, []));
            }
        }

        #endregion

        #region 执行与完成

        /// <summary>
        /// 执行分片并将原始异常交给所属批次。
        /// </summary>
        /// <param name="task">已就绪的工作项。</param>
        internal static void ExecuteWorkItem(ParallelJobWorkItem task)
        {
            bool previous = _executing;
            _executing = true;
            var batch = task.Batch;
            int index = task.SliceIndex;
            Exception? failure = null;
            try
            {
                task.Execute();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                _executing = previous;
                task.Batch = null!;
                task.Return();
                batch.Manager.FinishSlice(batch, index, failure);
            }
        }

        /// <summary>
        /// 记录失败并在最后一个分片结束时通知后继。
        /// </summary>
        /// <param name="batch">所属批次。</param>
        /// <param name="index">分片序号。</param>
        /// <param name="failure">执行异常，成功时为空。</param>
        private void FinishSlice(ParallelJobBatch batch, int index, Exception? failure)
        {
            if (failure != null)
            {
                lock (_batches)
                    (batch.Errors ??= new()).Add((batch.Index, index), failure);
            }
            if (Interlocked.Decrement(ref batch.Remaining) != 0)
                return;

            lock (_batches)
                Finish(batch);
        }

        /// <summary>
        /// 将就绪分片入队。无分片或需要取消的批次直接结算。
        /// </summary>
        /// <param name="batch">已无未完成前置的批次。</param>
        private void Activate(ParallelJobBatch batch)
        {
            if (!Dispatch(batch))
                Finish(batch);
        }

        /// <summary>
        /// 仅派发所有前置均成功的批次。
        /// </summary>
        /// <param name="batch">前置均已结束的批次。</param>
        /// <returns>有分片正在执行时返回真。</returns>
        private bool Dispatch(ParallelJobBatch batch)
        {
            if (batch.Errors != null)
            {
                batch.ReturnItems();
                return false;
            }

            int count = batch.Items.Count;
            if (count == 0)
                return false;
            // 派发线程持有最后一个计数，避免工作线程在列表清空前结算批次。
            batch.Remaining = count + 1;
            for (int i = 0; i < count; i++)
            {
                var item = batch.Items[i];
                item.Batch = batch;
                item.SliceIndex = i;
                if (_useSharedPool ? GlobalWorkerPool.TryEnqueue(item) : _workItemChannel!.Writer.TryWrite(item))
                    continue;

                item.Batch = null!;
                item.Return();
                (batch.Errors ??= new()).Add((batch.Index, i), new InvalidOperationException("作业分片入队失败。"));
                Interlocked.Decrement(ref batch.Remaining);
            }
            batch.Items.Clear();
            return Interlocked.Decrement(ref batch.Remaining) != 0;
        }

        /// <summary>
        /// 发布完成结果并迭代通知后继，复用当前后继列表处理空批次和取消链。
        /// </summary>
        /// <param name="batch">已结束的批次。</param>
        private void Finish(ParallelJobBatch batch)
        {
            batch.Status = batch.Errors == null ? 1 : -1;
            _outstandingJobs--;
            var successors = batch.Successors;
            int direct = successors.Count;
            for (int i = 0; i < successors.Count; i++)
            {
                var next = successors[i];
                if (i < direct)
                    next.InheritErrors(batch);
                if (--next.Pending != 0 || Dispatch(next))
                    continue;

                next.Status = next.Errors == null ? 1 : -1;
                _outstandingJobs--;
                foreach (var child in next.Successors)
                {
                    child.InheritErrors(next);
                    successors.Add(child);
                }
                next.Successors.Clear();
            }
            successors.Clear();
            Monitor.PulseAll(_batches);
        }

        #endregion

        #region 等待与异常交付

        /// <summary>
        /// 等待指定批次及其全部前置，重复等待仍交付原始失败。
        /// </summary>
        /// <param name="dependencies">当前组的有效句柄。</param>
        internal void Complete(ReadOnlySpan<JobHandle> dependencies)
        {
            if (!dependencies.IsEmpty)
                Wait(Combine(dependencies).Batch);
        }

        /// <summary>
        /// 识别从系统回调传出的等待失败，留到组末按原始来源统一交付。
        /// </summary>
        /// <param name="error">系统回调或依赖等待抛出的异常。</param>
        /// <returns>异常来自当前组的批次等待时返回真。</returns>
        internal bool CaptureJobFailure(Exception error)
        {
            if (error is not AggregateException)
                return false;

            bool found = false;
            for (int i = 0; i < _count; i++)
            {
                var batch = _batches[i];
                if (ReferenceEquals(batch.Delivery.Error, error))
                {
                    batch.Delivery.Escaped = true;
                    found = true;
                }
            }
            return found;
        }

        /// <summary>
        /// 将传出回调的失败按来源批次和分片顺序合并到本组异常中。
        /// </summary>
        /// <param name="exceptions">本组待报告的异常集合。</param>
        internal void CollectJobFailures(ref List<Exception>? exceptions)
        {
            for (int i = 0; i < _count; i++)
            {
                var batch = _batches[i];
                if (!batch.Delivery.Escaped)
                    continue;
                foreach (var error in batch.Errors!)
                    if (error.Key.Batch == i)
                        (exceptions ??= new()).Add(error.Value);
            }
        }

        /// <summary>
        /// 等待本世界所有批次并交付尚未报告的异常。
        /// </summary>
        internal void WaitUntilJobsCompleted() => Wait(null);

        /// <summary>
        /// 按同一超时预算等待批次或全部作业，只在出现失败时汇总异常。
        /// </summary>
        /// <param name="target">指定批次，空值表示等待全部。</param>
        private void Wait(ParallelJobBatch? target)
        {
            if (target?.Status == 1)
                return;

            lock (_batches)
            {
                long start = _jobTimeoutMs > 0 ? Stopwatch.GetTimestamp() : 0;
                while (target == null ? _outstandingJobs != 0 : target.Status == 0)
                {
                    int timeout = Timeout.Infinite;
                    if (_jobTimeoutMs > 0)
                    {
                        timeout = _jobTimeoutMs - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if (timeout <= 0)
                        {
                            HasTimedOut = true;
                            throw new TimeoutException($"并行作业在 {_jobTimeoutMs} 毫秒内未完成。");
                        }
                    }
                    Monitor.Wait(_batches, timeout);
                }

                if (target != null)
                {
                    if (target.Errors == null)
                        return;
                    var delivery = new AggregateException("并行作业执行失败。", target.Errors.Values);
                    foreach (var key in target.Errors.Keys)
                        _batches[key.Batch].Delivery.Error = delivery;
                    throw delivery;
                }

                List<Exception>? failures = null;
                for (int i = 0; i < _count; i++)
                {
                    var batch = _batches[i];
                    if (batch.Delivery.Error != null || batch.Errors == null)
                        continue;
                    foreach (var error in batch.Errors)
                        if (error.Key.Batch == i)
                            (failures ??= new()).Add(error.Value);
                }
                var workerError = Interlocked.Exchange(ref _firstJobException, null);
                if (workerError != null)
                    (failures ??= new()).Add(workerError);
                if (failures == null)
                    return;

                var aggregate = new AggregateException("并行作业执行失败。", failures);
                for (int i = 0; i < _count; i++)
                {
                    var batch = _batches[i];
                    if (batch.Errors != null && batch.Errors.First().Key.Batch == i)
                        batch.Delivery.Error ??= aggregate;
                }
                // 基础设施异常没有对应分片，保留整个汇总供组级异常处理。
                if (workerError != null)
                    throw new AggregateException("独立工作线程异常退出。", aggregate);
                throw aggregate;
            }
        }

        #endregion

        /// <summary>
        /// 停止并释放当前世界的独立工作线程。
        /// </summary>
        protected override void DisposeManagedResources()
        {
            if (_workItemChannel != null)
            {
                _workItemChannel.Writer.Complete();
                _cts!.Cancel();
                try
                {
                    Task.WhenAll(_workerTasks!).GetAwaiter().GetResult();
                }
                finally
                {
                    _cts.Dispose();
                }
            }
            // 在系统回调内释放世界时，组末仍需按批次收集未处理的异常。
            if (!_active)
                ReleaseResults();
        }
    }
}
