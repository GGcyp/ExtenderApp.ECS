using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ExtenderApp.ECS;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 多线程并行任务调度器。
    /// </summary>
    internal sealed class ParallelJobManager : DisposableObject
    {
        private readonly bool _workersEnabled;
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

        private int _outstandingJobs;

        /// <summary>
        /// 为 true 时 <see cref="AddWorkItem" /> 会将作业交给后台 worker；为 false 时调用会抛出异常。
        /// </summary>
        public bool WorkersEnabled => _workersEnabled;

        /// <summary>
        /// 当前未完成的作业数。
        /// </summary>
        public int OutstandingJobs => _outstandingJobs;

        public ParallelJobManager(bool enableBackgroundWorkers = true)
        {
            _workersEnabled = enableBackgroundWorkers;
            if (!_workersEnabled)
                return;

            _cts = new();
            _workerTasks = new();
            _allJobsDrained = new ManualResetEventSlim(initialState: true);
            _barrierStates = new();
            _workItemChannel = Channel.CreateUnbounded<ParallelJobWorkItem>(new()
            {
                SingleWriter = true,
                SingleReader = false,
                AllowSynchronousContinuations = false,
            });

            int workerCount = Math.Max(1, Settings.MaxParallelProcessorCount);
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
                        ExecuteAndCompleteWorkItem(task);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void ExecuteAndCompleteWorkItem(ParallelJobWorkItem task)
        {
            try
            {
                task.Execute();
            }
            finally
            {
                var barrierState = task.BarrierState;
                task.Retrun();
                if (barrierState is not null && Interlocked.Decrement(ref barrierState.Outstanding) == 0)
                    barrierState.Drained.Set();
                if (Interlocked.Decrement(ref _outstandingJobs) == 0)
                    _allJobsDrained!.Set();
            }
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
                    "当前 World 未启用并行作业调度。请使用 WorldOptions 配置 WorldParallelJobsMode.PerWorldWorkers，或不要调度 IParallelSystem 工作。");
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

            if (!_workItemChannel!.Writer.TryWrite(workItem))
            {
                if (barrierState is not null && Interlocked.Decrement(ref barrierState.Outstanding) == 0)
                    barrierState.Drained.Set();
                if (Interlocked.Decrement(ref _outstandingJobs) == 0)
                    _allJobsDrained!.Set();
                throw new InvalidOperationException("未能将作业入队。");
            }
        }

        /// <summary>
        /// 阻塞直至已入队作业全部执行完毕。等待期间主线程会 TryRead 并执行作业以协助排空；无就绪作业时在事件上短时阻塞。
        /// </summary>
        internal void WaitUntilJobsCompleted()
        {
            if (!_workersEnabled)
                return;

            var reader = _workItemChannel!.Reader;
            var sw = Stopwatch.StartNew();
            const int timeoutMs = 60_000;

            while (Volatile.Read(ref _outstandingJobs) != 0)
            {
                while (reader.TryRead(out var task))
                    ExecuteAndCompleteWorkItem(task);

                if (Volatile.Read(ref _outstandingJobs) == 0)
                    return;

                int elapsed = (int)sw.ElapsedMilliseconds;
                if (elapsed >= timeoutMs)
                {
                    throw new TimeoutException(
                        $"并行作业在 {timeoutMs} ms 内未完成（未完成数={Volatile.Read(ref _outstandingJobs)}）。");
                }

                int waitMs = Math.Min(250, timeoutMs - elapsed);
                _allJobsDrained!.Wait(waitMs);
            }
        }

        /// <summary>
        /// 阻塞直至指定屏障上的作业全部执行完毕。等待期间主线程会 TryRead 并执行作业以协助排空（可能顺手执行其他屏障的作业，无害且加速整体）；
        /// 无就绪作业时在该屏障的完成事件上短时阻塞。该屏障从未提交过作业时立即返回。
        /// </summary>
        /// <param name="barrier">屏障标记类型（如 <c>typeof(TBarrier)</c>）。</param>
        internal void WaitUntilBarrierCompleted(Type barrier)
        {
            if (!_workersEnabled)
                return;

            if (!_barrierStates!.TryGetValue(barrier, out var state))
                return;

            var reader = _workItemChannel!.Reader;
            long startTimestamp = Stopwatch.GetTimestamp();
            const int timeoutMs = 60_000;

            while (Volatile.Read(ref state.Outstanding) != 0)
            {
                while (reader.TryRead(out var task))
                    ExecuteAndCompleteWorkItem(task);

                if (Volatile.Read(ref state.Outstanding) == 0)
                    return;

                int elapsed = (int)((Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency);
                if (elapsed >= timeoutMs)
                {
                    throw new TimeoutException(
                        $"屏障“{barrier.Name}”上的并行作业在 {timeoutMs} ms 内未完成（未完成数={Volatile.Read(ref state.Outstanding)}）。");
                }

                int waitMs = Math.Min(250, timeoutMs - elapsed);
                state.Drained.Wait(waitMs);
            }
        }

        protected override void DisposeManagedResources()
        {
            if (!_workersEnabled)
                return;

            _workItemChannel!.Writer.Complete();
            _cts!.Cancel();
            try
            {
                Task.WhenAll(_workerTasks!).Wait();
            }
            catch
            {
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
    }
}