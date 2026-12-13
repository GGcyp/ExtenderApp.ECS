using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ExtenderApp.ECS;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 多线程并行任务调度器。支持两种后台执行模式：每 World 独立 worker 组，或全部 World 共享进程级 worker 池（见 <see cref="GlobalWorkerPool" />）。
    /// </summary>
    internal sealed class ParallelJobManager : DisposableObject
    {
        private readonly bool _workersEnabled;

        /// <summary>
        /// 为 true 时每次并行系统提交都会等待作业完成后返回。
        /// </summary>
        internal bool WaitForEachSubmission { get; }

        /// <summary>
        /// 为 true 时作业交给进程级共享池执行；为 false 时使用本实例的私有通道与 worker。
        /// </summary>
        private readonly bool _useSharedPool;

        private readonly Channel<ParallelJobWorkItem>? _workItemChannel;
        private readonly ConcurrentBag<Task>? _workerTasks;
        private readonly CancellationTokenSource? _cts;

        /// <summary>
        /// 未完成作业数归零时置为有信号，由零变正时复位；供同步等待阻塞而非纯自旋。
        /// </summary>
        private readonly ManualResetEventSlim? _allJobsDrained;

        /// <summary>
        /// 作业屏障表：键为屏障标记类型（如 <c>typeof(PhysicsBarrier)</c>），值为该屏障的未完成计数与完成事件。仅主线程读写。
        /// </summary>
        private readonly Dictionary<Type, ParallelBarrierState>? _barrierStates;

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
        /// 为 true 时 <see cref="AddWorkItem" /> 会将作业交给后台 worker；为 false 时调用会抛出异常。
        /// </summary>
        public bool WorkersEnabled => _workersEnabled;

        /// <summary>
        /// 后台 worker 数量；未启用并行时为 0。
        /// </summary>
        public int WorkerCount => _workerCount;

        /// <summary>
        /// 当前未完成的作业数。
        /// </summary>
        public int OutstandingJobs => _outstandingJobs;

        public ParallelJobManager(
            WorldParallelJobsMode mode = WorldParallelJobsMode.GlobalSharedWorkers,
            WorldParallelSchedulingMode schedulingMode = WorldParallelSchedulingMode.SafeSynchronous)
        {
            _workersEnabled = mode != WorldParallelJobsMode.Disabled;
            WaitForEachSubmission = schedulingMode == WorldParallelSchedulingMode.SafeSynchronous;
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

        private void CreateNewWorker()
        {
            var workerTask = Task.Factory.StartNew(
                WorkerLoop,
                _cts!.Token,
                TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                TaskScheduler.Default);

            _workerTasks!.Add(workerTask);
        }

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
                        GlobalWorkerPool.ExecuteWorkItem(task);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // 作业异常已在 GlobalWorkerPool.ExecuteWorkItem 中记录，此处仅兜底 Channel 基础设施异常。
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
            task.Return();
            if (barrierState is not null && Interlocked.Decrement(ref barrierState.Outstanding) == 0)
                barrierState.Drained.Set();
            if (Interlocked.Decrement(ref _outstandingJobs) == 0)
                _allJobsDrained!.Set();
        }

        /// <summary>
        /// 若存在记录的作业异常则取出并以其原始调用栈重抛（不重新包装）：先各屏障（主线程读取，执行线程只写字段），再全局槽。
        /// </summary>
        private void ThrowRecordedJobExceptionIfAny()
        {
            if (_barrierStates is not null)
            {
                foreach (var state in _barrierStates.Values)
                {
                    var barrierEx = Interlocked.Exchange(ref state.FirstException, null);
                    if (barrierEx is not null)
                        ExceptionDispatchInfo.Capture(barrierEx).Throw();
                }
            }

            var ex = Interlocked.Exchange(ref _firstJobException, null);
            if (ex is not null)
                ExceptionDispatchInfo.Capture(ex).Throw();
        }

        public void AddWorkItem(ParallelJobWorkItem workItem)
            => AddWorkItem(workItem, null);

        /// <summary>
        /// 将作业入队，并可选地挂到指定屏障上（屏障标记类型由调用方以 <c>typeof(TBarrier)</c> 形式传入）。
        /// </summary>
        /// <param name="workItem">要执行的作业。</param>
        /// <param name="barrier">屏障标记类型；null 表示不参与屏障。</param>
        public void AddWorkItem(ParallelJobWorkItem workItem, Type? barrier)
        {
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
                if (!_barrierStates!.TryGetValue(barrier, out barrierState))
                {
                    barrierState = new ParallelBarrierState();
                    _barrierStates.Add(barrier, barrierState);
                }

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
        /// 取一件作业供主线程协助执行：本地模式读本地通道，共享模式读全局池通道。
        /// </summary>
        private bool TryStealWork([MaybeNullWhen(false)] out ParallelJobWorkItem task)
        {
            if (_useSharedPool)
                return GlobalWorkerPool.TryDequeue(out task);

            return _workItemChannel!.Reader.TryRead(out task);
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
                GlobalWorkerPool.ExecuteWorkItem(task);
        }

        /// <summary>
        /// 阻塞直至已入队作业全部执行完毕。等待期间主线程会 TryRead 并执行作业以协助排空；无就绪作业时在事件上短时阻塞。
        /// </summary>
        internal void WaitUntilJobsCompleted()
        {
            if (!_workersEnabled)
                return;

            var sw = Stopwatch.StartNew();
            const int timeoutMs = 60_000;

            while (Volatile.Read(ref _outstandingJobs) != 0)
            {
                while (TryStealWork(out var task))
                    GlobalWorkerPool.ExecuteWorkItem(task);

                if (Volatile.Read(ref _outstandingJobs) == 0)
                    break;

                int elapsed = (int)sw.ElapsedMilliseconds;
                if (elapsed >= timeoutMs)
                {
                    throw new TimeoutException(
                        $"并行作业在 {timeoutMs} ms 内未完成（未完成数={Volatile.Read(ref _outstandingJobs)}）。");
                }

                int waitMs = Math.Min(250, timeoutMs - elapsed);
                _allJobsDrained!.Wait(waitMs);
            }

            ThrowRecordedJobExceptionIfAny();
        }

        /// <summary>
        /// 阻塞直至指定屏障上的作业全部执行完毕。等待期间主线程会 TryRead 并执行作业以协助排空（可能顺手执行其他屏障的作业，无害且加速整体）； 无就绪作业时在该屏障的完成事件上短时阻塞。该屏障从未提交过作业时立即返回。
        /// </summary>
        /// <param name="barrier">屏障标记类型（如 <c>typeof(TBarrier)</c>）。</param>
        internal void WaitUntilBarrierCompleted(Type barrier)
        {
            if (!_workersEnabled)
                return;

            if (!_barrierStates!.TryGetValue(barrier, out var state))
                return;

            long startTimestamp = Stopwatch.GetTimestamp();
            const int timeoutMs = 60_000;
            int requeuedCount = 0;

            while (Volatile.Read(ref state.Outstanding) != 0)
            {
                while (TryStealWork(out var task))
                {
                    // 其他屏障的作业放回队尾：兑现「等待本屏障不会执行其他屏障的作业」的承诺，避免主线程被无关屏障的慢作业卡住；
                    // 连续放回达到上限则停止协助，防止通道仅剩该作业时反复取放自旋。
                    if (task.BarrierState is not null && !ReferenceEquals(task.BarrierState, state))
                    {
                        RequeueWorkItem(task);
                        if (++requeuedCount >= MaxStealRequeueCount)
                            break;
                        continue;
                    }

                    requeuedCount = 0;
                    GlobalWorkerPool.ExecuteWorkItem(task);
                }

                if (Volatile.Read(ref state.Outstanding) == 0)
                    break;

                int elapsed = (int)((Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency);
                if (elapsed >= timeoutMs)
                {
                    throw new TimeoutException(
                        $"屏障“{barrier.Name}”上的并行作业在 {timeoutMs} ms 内未完成（未完成数={Volatile.Read(ref state.Outstanding)}）。");
                }

                int waitMs = Math.Min(250, timeoutMs - elapsed);
                state.Drained.Wait(waitMs);
            }

            ThrowRecordedJobExceptionIfAny();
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
                catch
                {
                }
            }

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
