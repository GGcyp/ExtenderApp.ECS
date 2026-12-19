using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 多线程并行任务调度器。支持两种后台执行模式：每 World 独立 worker 组，或全部 World 共享进程级 worker 池（见 <see cref="GlobalWorkerPool" />）。
    /// </summary>
    internal sealed class ParallelJobManager : DisposableObject
    {
        [ThreadStatic]
        private static bool _executing;

        /// <summary>
        /// 当前线程是否正在执行并行作业，包括主线程协助执行的作业。
        /// </summary>
        internal static bool IsExecuting => _executing;

        /// <summary>
        /// 执行一件作业：异常记录到作业所属管理器，完成后通知其更新计数与事件。本地 worker 与主线程协助路径共用。
        /// </summary>
        internal static void ExecuteWorkItem(ParallelJobWorkItem task)
        {
            bool previous = _executing;
            _executing = true;
            try
            {
                task.Execute();
            }
            catch (Exception ex)
            {
                task.Manager.RecordException(task, ex);
            }
            finally
            {
                _executing = previous;
                task.Manager.CompleteWorkItem(task);
            }
        }

        private readonly bool _workersEnabled;

        /// <summary>
        /// 提交作业的合法线程 Id（创建 World 的主线程）。并行作业内禁止嵌套提交，等待与屏障表都依赖该单写者约定。
        /// </summary>
        private readonly int _ownerThreadId;

        /// <summary>
        /// 为 true 时每次并行系统提交都会等待作业完成后返回。
        /// </summary>
        internal bool WaitForEachSubmission { get; }

        /// <summary>
        /// 为 true 时作业交给进程级共享池执行；为 false 时使用本实例的私有通道与 worker。
        /// </summary>
        private readonly bool _useSharedPool;

        /// <summary>
        /// 作业等待超时（毫秒），0 表示不限制。
        /// </summary>
        private readonly int _jobTimeoutMs;

        private readonly Channel<ParallelJobWorkItem>? _workItemChannel;
        private readonly ConcurrentBag<Task>? _workerTasks;
        private readonly CancellationTokenSource? _cts;

        /// <summary>
        /// 未完成作业数归零时置为有信号，由零变正时复位；供同步等待阻塞而非纯自旋。
        /// </summary>
        private readonly ManualResetEventSlim? _allJobsDrained;

        /// <summary>
        /// 作业屏障表：键为屏障标记类型（如 <c>typeof(PhysicsBarrier)</c>），值为该屏障的未完成计数与完成事件。主线程提交与查询，执行线程仅更新字段；并发容器作为线程安全兜底。
        /// </summary>
        private readonly ConcurrentDictionary<Type, ParallelBarrierState>? _barrierStates;

        /// <summary>
        /// 后台 worker 数量（构造时确定，运行期不变）。
        /// </summary>
        private readonly int _workerCount;

        /// <summary>
        /// 屏障等待协助执行时，连续放回其他屏障作业的上限（防自旋）。
        /// </summary>
        private const int MaxStealRequeueCount = 8;

        /// <summary>
        /// 首个作业执行异常。由任意执行线程（worker 或主线程窃取路径）记录， 主线程在等待排空完成后取出并重抛；未启用并行时始终为 null。
        /// </summary>
        private Exception? _firstJobException;

        private int _outstandingJobs;

        /// <summary>
        /// 等待超时后暂停调度，直到世界完成恢复。
        /// </summary>
        internal bool HasTimedOut { get; private set; }

        /// <summary>
        /// 在所有在途作业结束后恢复作业调度。
        /// </summary>
        internal void RecoverAfterTimeout()
        {
            WaitUntilJobsCompleted();
            HasTimedOut = false;
        }

        /// <summary>
        /// 拒绝非世界线程、嵌套作业及超时后的提交。
        /// </summary>
        internal void CheckSubmission()
        {
            ThrowIfDisposed();
            if (IsExecuting || Environment.CurrentManagedThreadId != _ownerThreadId)
                throw new InvalidOperationException("仅允许在创建 World 的主线程提交并行作业，禁止在并行作业内嵌套提交。");
            if (HasTimedOut)
                throw new InvalidOperationException("并行作业等待已超时，请先恢复世界。");
        }

        /// <summary>
        /// 为 true 时 <see cref="AddWorkItem" /> 会将作业交给后台 worker；为 false 时调用会抛出异常。
        /// </summary>
        public bool WorkersEnabled => _workersEnabled;

        /// <summary>
        /// 后台 worker 数量；未启用并行时为 0。
        /// </summary>
        public int WorkerCount => _workerCount;

        /// <summary>
        /// 当前未完成的作业数（volatile 读取，保证跨线程可见性）。
        /// </summary>
        public int OutstandingJobs => Volatile.Read(ref _outstandingJobs);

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
            _allJobsDrained = new ManualResetEventSlim(initialState: true);
            _barrierStates = new();

            if (_useSharedPool)
            {
                _workerCount = GlobalWorkerPool.WorkerCount;
                return;
            }

            _cts = new();
            _workerTasks = new();
            _workItemChannel = Channel.CreateUnbounded<ParallelJobWorkItem>(new()
            {
                SingleWriter = true,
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
        /// 独立模式的 worker 循环，从当前 World 的通道取作业，取消或关闭通道时退出。
        /// </summary>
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

        /// <summary>
        /// 记录作业执行异常：按作业归属（屏障或无屏障）写入对应槽，仅保留首个异常。
        /// </summary>
        internal void RecordException(ParallelJobWorkItem task, Exception ex)
        {
            var barrierState = task.BarrierState;
            if (barrierState is not null)
                Interlocked.CompareExchange(ref barrierState.FirstException, ex, null);
            else
                Interlocked.CompareExchange(ref _firstJobException, ex, null);
        }

        /// <summary>
        /// 完成一件作业：归还工作项、更新屏障与全局未完成计数，并在归零时置完成事件。由执行线程（worker 或协助执行的主线程）调用。
        /// </summary>
        internal void CompleteWorkItem(ParallelJobWorkItem task)
        {
            var barrierState = task.BarrierState;
            task.Manager = null!;
            task.BarrierState = null;
            task.Return();
            if (barrierState is not null && Interlocked.Decrement(ref barrierState.Outstanding) == 0)
                TrySet(barrierState.Drained);
            if (Interlocked.Decrement(ref _outstandingJobs) == 0)
                TrySet(_allJobsDrained!);
        }

        /// <summary>
        /// 置位完成事件；管理器销毁期间事件可能已释放，此时无任何等待方，忽略 ObjectDisposedException。
        /// </summary>
        private static void TrySet(ManualResetEventSlim evt)
        {
            try
            {
                evt.Set();
            }
            catch (ObjectDisposedException)
            {
                // 销毁路径竞态：事件已随管理器释放且无等待方，安全忽略。
            }
        }

        /// <summary>
        /// 收集全部已记录的作业异常（各屏障槽 + 全局槽，一次性清空）后聚合抛出：单个异常保留原始调用栈，多个异常用 AggregateException 聚合。
        /// </summary>
        private void ThrowRecordedJobExceptionIfAny()
        {
            List<Exception>? exceptions = null;
            if (_barrierStates is not null)
            {
                foreach (var state in _barrierStates.Values)
                {
                    var barrierEx = Interlocked.Exchange(ref state.FirstException, null);
                    if (barrierEx is not null)
                        (exceptions ??= new()).Add(barrierEx);
                }
            }

            var ex = Interlocked.Exchange(ref _firstJobException, null);
            if (ex is not null)
                (exceptions ??= new()).Add(ex);

            if (exceptions is null)
                return;

            if (exceptions.Count == 1)
                ExceptionDispatchInfo.Capture(exceptions[0]).Throw();

            throw new AggregateException("并行作业执行期间有多个异常。", exceptions);
        }

        /// <summary>
        /// 只收集并抛出指定屏障槽的作业异常，不触碰其它屏障槽与全局槽（留给组尾统一抛出）。
        /// </summary>
        private void ThrowBarrierJobExceptionIfAny(ParallelBarrierState state)
        {
            var ex = Interlocked.Exchange(ref state.FirstException, null);
            if (ex is not null)
                ExceptionDispatchInfo.Capture(ex).Throw();
        }

        /// <summary>
        /// 提交一个不挂到指定屏障的作业，由全局等待流程收尾。
        /// </summary>
        /// <param name="workItem">待执行的作业。</param>
        public void AddWorkItem(ParallelJobWorkItem workItem)
            => AddWorkItem(workItem, null);

        /// <summary>
        /// 将作业入队，并可选地挂到指定屏障上（屏障标记类型由调用方以 <c>typeof(TBarrier)</c> 形式传入）。
        /// </summary>
        /// <param name="workItem">要执行的作业。</param>
        /// <param name="barrier">屏障标记类型；null 表示不参与屏障。</param>
        public void AddWorkItem(ParallelJobWorkItem workItem, Type? barrier)
        {
            CheckSubmission();
            if (!_workersEnabled)
            {
                throw new InvalidOperationException(
                    "当前 World 未启用并行作业调度。请使用 WorldOptions 配置 WorldParallelJobsMode.PerWorldWorkers 或 GlobalSharedWorkers，或不要调度 IParallelSystem 工作。");
            }

            int newOutstanding = Interlocked.Increment(ref _outstandingJobs);
            if (newOutstanding == 1)
                _allJobsDrained!.Reset();

            ParallelBarrierState? barrierState = null;
            if (barrier is not null)
            {
                barrierState = _barrierStates!.GetOrAdd(barrier, _ => new ParallelBarrierState());
                if (Interlocked.Increment(ref barrierState.Outstanding) == 1)
                    barrierState.Drained.Reset();
            }

            workItem.BarrierState = barrierState;
            workItem.Manager = this;

            bool enqueued = _useSharedPool
                ? GlobalWorkerPool.TryEnqueue(workItem)
                : _workItemChannel!.Writer.TryWrite(workItem);

            if (!enqueued)
            {
                if (barrierState is not null && Interlocked.Decrement(ref barrierState.Outstanding) == 0)
                    barrierState.Drained.Set();
                if (Interlocked.Decrement(ref _outstandingJobs) == 0)
                    _allJobsDrained!.Set();
                throw new InvalidOperationException("未能将作业入队。");
            }
        }

        /// <summary>
        /// 取一件本管理器提交的作业供主线程协助执行：本地模式读本地通道，共享模式读全局池通道； 取到其它管理器提交的作业时放回队尾。连续放回达到 <paramref name="requeueCount" /> 上限时停止协助（防自旋）。
        /// </summary>
        private bool TryStealWork([MaybeNullWhen(false)] out ParallelJobWorkItem task, ref int requeueCount)
        {
            task = default;
            while (requeueCount < MaxStealRequeueCount)
            {
                if (_useSharedPool)
                {
                    if (!GlobalWorkerPool.TryDequeue(out task))
                        return false;
                }
                else if (!_workItemChannel!.Reader.TryRead(out task))
                {
                    return false;
                }

                if (!ReferenceEquals(task.Manager, this))
                {
                    RequeueWorkItem(task);
                    requeueCount++;
                    continue;
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// 将不属于本次等待的作业放回队尾；通道写入失败（理论不发生）时直接执行，避免作业丢失。
        /// </summary>
        private void RequeueWorkItem(ParallelJobWorkItem task)
        {
            bool enqueued = _useSharedPool
                ? GlobalWorkerPool.TryEnqueue(task)
                : _workItemChannel!.Writer.TryWrite(task);
            if (!enqueued)
                ExecuteWorkItem(task);
        }

        /// <summary>
        /// 阻塞直至已入队作业全部执行完毕。等待期间主线程会 TryRead 并执行作业以协助排空；无就绪作业时在事件上短时阻塞。
        /// </summary>
        internal void WaitUntilJobsCompleted()
        {
            if (!_workersEnabled)
                return;

            // 每次等待只记录局部时间戳，不创建或共享计时器对象。
            long startTimestamp = Stopwatch.GetTimestamp();

            while (Volatile.Read(ref _outstandingJobs) != 0)
            {
                int requeueCount = 0;
                while (TryStealWork(out var task, ref requeueCount))
                    ExecuteWorkItem(task);

                if (Volatile.Read(ref _outstandingJobs) == 0)
                    break;

                int waitMs = 250;
                if (_jobTimeoutMs > 0)
                {
                    int elapsed = (int)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
                    if (elapsed >= _jobTimeoutMs)
                    {
                        HasTimedOut = true;
                        throw new TimeoutException(
                            $"并行作业在 {_jobTimeoutMs} ms 内未完成（未完成数={Volatile.Read(ref _outstandingJobs)}）。");
                    }

                    waitMs = Math.Min(250, _jobTimeoutMs - elapsed);
                }

                _allJobsDrained!.Wait(waitMs);
            }

            ThrowRecordedJobExceptionIfAny();
        }

        /// <summary>
        /// 等待指定屏障的作业完成。主线程只协助执行本屏障的作业，未提交过作业的屏障立即返回。
        /// </summary>
        /// <param name="barrier">屏障标记类型（如 <c>typeof(TBarrier)</c>）。</param>
        internal void WaitUntilBarrierCompleted(Type barrier)
        {
            if (!_workersEnabled)
                return;

            if (!_barrierStates!.TryGetValue(barrier, out var state))
                return;

            long startTimestamp = Stopwatch.GetTimestamp();

            while (Volatile.Read(ref state.Outstanding) != 0)
            {
                int requeueCount = 0;
                while (TryStealWork(out var task, ref requeueCount))
                {
                    // 其他屏障的作业放回队尾：兑现「等待本屏障不会执行其他屏障的作业」的承诺，避免主线程被无关屏障的慢作业卡住； 连续放回达到上限则停止协助，防止通道仅剩该作业时反复取放自旋。
                    if (!ReferenceEquals(task.BarrierState, state))
                    {
                        RequeueWorkItem(task);
                        if (++requeueCount >= MaxStealRequeueCount)
                            break;
                        continue;
                    }

                    requeueCount = 0;
                    ExecuteWorkItem(task);
                }

                if (Volatile.Read(ref state.Outstanding) == 0)
                    break;

                int waitMs = 250;
                if (_jobTimeoutMs > 0)
                {
                    int elapsed = (int)((Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency);
                    if (elapsed >= _jobTimeoutMs)
                    {
                        HasTimedOut = true;
                        throw new TimeoutException(
                            $"屏障“{barrier.Name}”上的并行作业在 {_jobTimeoutMs} ms 内未完成（未完成数={Volatile.Read(ref state.Outstanding)}）。");
                    }

                    waitMs = Math.Min(250, _jobTimeoutMs - elapsed);
                }

                state.Drained.Wait(waitMs);
            }

            ThrowBarrierJobExceptionIfAny(state);
        }

        protected override void DisposeManagedResources()
        {
            if (!_workersEnabled)
                return;

            // 共享模式的通道与 worker 属于进程级 GlobalWorkerPool，随进程常驻，此处仅清理本实例资源。
            if (!_useSharedPool)
            {
                _workItemChannel!.Writer.Complete();
                _cts!.Cancel();
                try
                {
                    Task.WhenAll(_workerTasks!).Wait();
                }
                catch (AggregateException ex)
                {
                    // worker 聚合异常不静默丢弃：无既有作业异常时记录，Dispose 路径不再上抛。
                    Interlocked.CompareExchange(ref _firstJobException, ex, null);
                }
            }

            _cts?.Dispose();
            _allJobsDrained?.Dispose();
            if (_barrierStates is not null)
            {
                foreach (var state in _barrierStates.Values)
                    state.Drained.Dispose();
                _barrierStates.Clear();
            }
        }
    }

    /// <summary>
    /// 单个作业屏障的内部状态：未完成作业数与完成事件。仅由主线程创建与查询；工作线程只更新字段（Interlocked 与事件）。
    /// </summary>
    internal sealed class ParallelBarrierState
    {
        /// <summary>
        /// 该屏障上未完成的作业数。
        /// </summary>
        internal int Outstanding;

        /// <summary>
        /// 未完成作业数归零时置为有信号。
        /// </summary>
        internal readonly ManualResetEventSlim Drained = new(initialState: true);

        /// <summary>
        /// 该屏障上首个作业执行异常（由执行线程记录，主线程在等待该屏障排空后抛出）。
        /// </summary>
        internal Exception? FirstException;
    }
}