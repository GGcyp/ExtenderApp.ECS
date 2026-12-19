using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 默认共享模式使用的进程级后台线程池。首次使用时启动，不随单个 World 销毁。
    /// </summary>
    internal static class GlobalWorkerPool
    {
        private static readonly ConcurrentQueue<ParallelJobWorkItem> JobQueue = new();
        private static readonly SemaphoreSlim AvailableJobs = new(0);

        /// <summary>
        /// 后台线程数量在初始化时确定。
        /// </summary>
        public static int WorkerCount { get; }

        static GlobalWorkerPool()
        {
            WorkerCount = Math.Max(1, Settings.MaxParallelProcessorCount);
            for (int i = 0; i < WorkerCount; i++)
            {
                Thread worker = new(WorkerLoop)
                {
                    IsBackground = true,
                    Name = $"ECS Shared Worker {i + 1}",
                };
                worker.Start();
            }
        }

        /// <summary>
        /// 先入队再发出一个信号；放回队尾的作业也走同一条路径。
        /// </summary>
        public static bool TryEnqueue(ParallelJobWorkItem workItem)
        {
            JobQueue.Enqueue(workItem);
            AvailableJobs.Release();
            return true;
        }

        /// <summary>
        /// 主线程协助时不阻塞，且必须先消耗一个信号才能取作业。
        /// </summary>
        public static bool TryDequeue([MaybeNullWhen(false)] out ParallelJobWorkItem workItem)
        {
            if (!AvailableJobs.Wait(0))
            {
                workItem = default;
                return false;
            }

            workItem = DequeueSignaled();
            return true;
        }

        /// <summary>取出一个作业。调用方必须先取得一个信号量许可。</summary>
        private static ParallelJobWorkItem DequeueSignaled()
        {
            if (JobQueue.TryDequeue(out var workItem))
                return workItem;

            throw new InvalidOperationException("共享作业收到信号，但队列为空。");
        }

        /// <summary>进程级后台线程的循环；空闲时阻塞，每取得一个许可就执行一个作业。</summary>
        private static void WorkerLoop()
        {
            while (true)
            {
                // 没有作业时阻塞在复用的信号量上，不创建异步等待对象。
                AvailableJobs.Wait();
                var workItem = DequeueSignaled();
                try
                {
                    ParallelJobManager.ExecuteWorkItem(workItem);
                }
                catch (Exception ex)
                {
                    // 隔离作业收尾中的意外异常，避免它中止后台线程。
                    Debug.WriteLine($"全局 worker 执行作业收尾时发生异常：{ex}");
                }
            }
        }
    }
}