using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Systems.Parallels
{
    /// <summary>
    /// 并行系统扩展工具类，用于将实体查询核心展开为同一批次中的分片。
    /// </summary>
    internal static class ParallelSystemsExpansion
    {
        /// <summary>
        /// 构建分片并一次性发布所有前置关系。
        /// </summary>
        /// <typeparam name="TSystem">并行系统类型。</typeparam>
        /// <param name="manager">作业管理器。</param>
        /// <param name="queryCore">匹配当前世界原型的查询。</param>
        /// <param name="context">作业更新上下文。</param>
        /// <param name="system">各分片使用的系统值。</param>
        /// <param name="dependencies">前置句柄。</param>
        /// <returns>本次提交的句柄。</returns>
        internal static JobHandle Schedule<TSystem>(this ParallelJobManager manager, EntityQueryCore queryCore,
            SystemUpdateContext context, in TSystem system, ReadOnlySpan<JobHandle> dependencies)
            where TSystem : struct, IParallelSystem
        {
            if (!queryCore.BelongsTo(context.CurrentWorld.ArchetypeRepository))
                throw new ArgumentException("并行查询不属于当前世界。", nameof(queryCore));

            var batch = manager.Prepare(typeof(TSystem), dependencies);
            try
            {
                var head = queryCore.GetArchetypeSegmentHead();
                if (head != null)
                {
                    foreach (var segment in head)
                    {
                        var archetype = segment.Archetype;
                        if (archetype.EntityCount == 0)
                            continue;
                        if (!manager.WorkersEnabled)
                            throw new InvalidOperationException("当前世界未启用并行作业调度。");

                        AddSlices(batch, archetype, context, system);
                    }
                }
            }
            catch
            {
                batch.ReturnItems();
                throw;
            }

            return manager.Submit(batch, dependencies);
        }

        /// <summary>
        /// 按连续实体段切分已对齐的原型，未对齐时保留整原型分片。
        /// </summary>
        /// <typeparam name="TSystem">并行系统类型。</typeparam>
        /// <param name="batch">所属批次。</param>
        /// <param name="archetype">匹配原型。</param>
        /// <param name="context">当前更新上下文。</param>
        /// <param name="system">待复制的系统值。</param>
        private static void AddSlices<TSystem>(ParallelJobBatch batch, Archetype archetype,
            SystemUpdateContext context, in TSystem system) where TSystem : struct, IParallelSystem
        {
            var provider = ParallelSystemProvider.Get<TSystem>();
            if (!AreAllColumnsAligned(archetype))
            {
                batch.Items.Add(provider.Rent(new JobEntityQuery(archetype), context, system));
                return;
            }

            int total = archetype.Entities.Count;
            int targetSlices = Math.Max(1, batch.Manager.WorkerCount) * 2;
            int span = Math.Max(Settings.ParallelJobMinSegmentSpan, (total + targetSlices - 1) / targetSlices);
            for (int start = 0; start < total; start += span)
            {
                int length = Math.Min(span, total - start);
                batch.Items.Add(provider.Rent(new JobEntityQuery(archetype, start, length), context, system));
            }
        }

        /// <summary>
        /// 检查原型所有组件列的块段是否与实体段一一对齐。 空组件（tag）列没有块列表，视为恒对齐。
        /// </summary>
        internal static bool AreAllColumnsAligned(Archetype archetype)
            => archetype.AreColumnsAlignedWithEntities();
    }
}
