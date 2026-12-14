using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 进程级共享并行作业执行池：为 WorldParallelJobsMode.GlobalSharedWorkers 模式的多个 World 提供统一的后台 worker。
    /// 池在首次使用时创建并常驻整个进程，不随 World 销毁而释放。
    /// </summary>
    internal static class GlobalWorkerPool
    {
        /// <summary>
        /// 全局作业通道：多写者（各 World 主线程）多读者（worker 与协助执行的主线程）。
        /// </summary>
        private static readonly Channel<ParallelJobWorkItem> JobChannel = Channel.CreateUnbounded<ParallelJobWorkItem>(new()
        {
            SingleWriter = false,
            SingleReader = false,
            AllowSynchronousContinuations = false,
        });

        /// <summary>
        /// 常驻 worker 任务集合（仅观察用，进程内不销毁）。
        /// </summary>
        private static readonly List<Task> WorkerTasks = new();

        /// <summary>
        /// worker 数量（构造时确定，运行期不变）。
        /// </summary>
        public static int WorkerCount { get; }

        static GlobalWorkerPool()
        {
            WorkerCount = Math.Max(1, Settings.MaxParallelProcessorCount);
            for (int i = 0; i < WorkerCount; i++)
            {
                WorkerTasks.Add(Task.Factory.StartNew(
                    () => WorkerLoop(JobChannel.Reader),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
                    TaskScheduler.Default));
            }
        }

        /// <summary>
        /// 将作业写入全局通道（无界通道，写入失败视为内部错误）。
        /// </summary>
        public static bool TryEnqueue(ParallelJobWorkItem workItem)
            => JobChannel.Writer.TryWrite(workItem);

        /// <summary>
        /// 从全局通道取一件作业（供等待中的主线程协助执行）。
        /// </summary>
        public static bool TryDequeue([MaybeNullWhen(false)] out ParallelJobWorkItem workItem)
            => JobChannel.Reader.TryRead(out workItem);

        /// <summary>
        /// 执行一件作业：异常记录到作业所属管理器，完成后通知其更新计数与事件。本地 worker 与主线程协助路径共用。
        /// </summary>
        public static void ExecuteWorkItem(ParallelJobWorkItem task)
        {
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
                task.Manager.CompleteWorkItem(task);
            }
        }

        private static async Task WorkerLoop(ChannelReader<ParallelJobWorkItem> reader)
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var task))
                {
                    try
                    {
                        ExecuteWorkItem(task);
                    }
                    catch (Exception ex)
                    {
                        // 作业级异常隔离：单件作业收尾路径的异常不得终止全局 worker（worker 是进程级不可再生资源），记录后继续消费。
                        Debug.WriteLine($"全局 worker 执行作业收尾时出现异常：{ex}");
                    }
                }
            }
        }
    }
}
