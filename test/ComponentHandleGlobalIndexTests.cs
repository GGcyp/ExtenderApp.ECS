using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Entities;
using Xunit;

namespace ECSTest;

/// <summary>
/// 回归测试：组件句柄 <see cref="ExtenderApp.ECS.Components.ComponentHandle.GlobalIndex" /> 在实体销毁、原型搬移后的正确性。
/// </summary>
/// <remarks>
/// 修复背景：<see cref="ExtenderApp.ECS.Archetypes.ArchetypeChunkManager.TryGetComponentHandle" /> 的槽位复用分支不刷新行号，
/// 叠加段移除时槽位残留与 <c>RemoveEmptySegments</c> 的全数组兜底回收，会使同一句柄对象被对象池二次租用、
/// <c>GlobalIndex</c> 被其他槽位覆盖，最终 <see cref="EntityComponentLookup.TryGetComponent{T}(out T)" /> 读错行并吞异常返回 false。
/// </remarks>
public sealed class ComponentHandleGlobalIndexTests
{
    /// <summary>
    /// 连续获取 lookup 的实体数；足够大以保证耗尽池中残留对象（含旧缺陷下双重入池的同一句柄对象）。
    /// </summary>
    private const int LookupRentCount = 300;

    /// <summary>
    /// 实体销毁（段唯一行）后句柄只应入池一次；随后大量实体租用句柄，不应出现两个槽位共享同一句柄对象导致读数错误。
    /// </summary>
    [Fact]
    public void DestroyEntity_ThenManyLookups_NoHandleSharingAcrossSlots()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        _ = world.GetEntityComponentLookup(e); // 租用句柄
        world.DestroyEntity(e); // 旧缺陷：槽位残留 + 兜底回收导致同一句柄双重入池

        var lookups = new List<EntityComponentLookup>(LookupRentCount);
        for (var i = 0; i < LookupRentCount; i++)
        {
            var entity = world.CreateEntity(new TestPosition { X = i, Y = i });
            lookups.Add(world.GetEntityComponentLookup(entity));
        }

        for (var i = 0; i < LookupRentCount; i++)
        {
            Assert.True(lookups[i].TryGetComponent(out TestPosition p), $"实体 {i} 的句柄读数失败，疑似句柄对象跨槽位共享。");
            Assert.Equal((float)i, p.X);
            Assert.Equal((float)i, p.Y);
        }
    }

    /// <summary>
    /// 实体挂组件搬移（源段唯一行变空）后，被搬实体的句柄不应被错误回收；其他实体随后租用句柄，原 lookup 读数仍正确。
    /// </summary>
    [Fact]
    public void AddComponent_Migration_ThenOtherLookups_OriginalLookupReadsCorrectly()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 1, Y = 2 }, new TestVelocity { Dx = 3, Dy = 4 });
        var lookup = world.GetEntityComponentLookup(e);

        // 搬移：e 是源段唯一行，搬走后源段变空（旧缺陷下句柄被 RemoveEmptySegments 错误回收入池）
        world.AddComponent(e, new TestTag { Value = 7 });

        // 其他实体连续租用句柄，旧缺陷下会 Rent 到被错误回收的句柄对象并覆盖其行号
        for (var i = 0; i < LookupRentCount; i++)
        {
            var other = world.CreateEntity(new TestPosition { X = 100 + i, Y = 200 + i });
            _ = world.GetEntityComponentLookup(other);
        }

        Assert.True(lookup.TryGetComponent(out TestPosition p), "搬移后原实体句柄读数失败。");
        Assert.Equal(1f, p.X);
        Assert.Equal(2f, p.Y);
        Assert.True(lookup.TryGetComponent(out TestVelocity v));
        Assert.Equal(3f, v.Dx);
        Assert.Equal(4f, v.Dy);
    }
}
