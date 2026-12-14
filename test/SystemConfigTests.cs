using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// SystemConfig：直接结构修改守卫、默认与显式运行顺序、环检测与校验错误。
/// </summary>
public sealed class SystemConfigTests
{
    /// <summary>各系统 OnUpdate 的执行顺序记录。</summary>
    private static readonly List<string> Order = new();

    private sealed class SpawnSystem : ISystem
    {
        public static int SpawnCount;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            for (int i = 0; i < SpawnCount; i++)
                updateContext.CreateEntity(new TestPosition());
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class CountReaderSystem : ISystem
    {
        public static int ObservedCount;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => ObservedCount = updateContext.GetEntityCount();

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class IllegalSpawnSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.CreateEntity(new TestPosition());

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class IllegalAddComponentSystem : ISystem
    {
        public static Entity Target;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddComponent<TestTag>(Target);

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class BufferCreateSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            var entity = updateContext.CommandBuffer.CreateEntity();
            updateContext.CommandBuffer.AddComponent<TestPosition>(entity);
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class DestroySystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            var entity = updateContext.CreateEntity(new TestPosition());
            updateContext.DestroyEntity(entity);
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class AddComponentSystem : ISystem
    {
        public static Entity Target;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddComponent<TestTag>(Target);

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class OrderStructSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Order.Add("Struct");
            updateContext.CreateEntity(new TestPosition());
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class OrderNormalSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => Order.Add("Normal");

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class OrderSystemA : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => Order.Add("A");

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class OrderSystemB : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => Order.Add("B");

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class OrderSystemC : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => Order.Add("C");

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class MultiAddSystem : ISystem
    {
        public static Entity Target;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddComponent<TestPosition, TestVelocity>(Target);

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    private sealed class MultiCreateSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.CreateEntity(new TestPosition { X = 1 }, new TestVelocity { Dx = 2 });

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    [Fact]
    public void StructuralSystem_CanSpawn_AndLaterSystemSeesItImmediately()
    {
        SpawnSystem.SpawnCount = 3;
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<SpawnSystem>(new SystemConfig { DirectStructuralChanges = true });
        world.AddDefaultFrameSystem<CountReaderSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(3, CountReaderSystem.ObservedCount);
    }

    [Fact]
    public void StructuralSystem_CanCreateAndDestroyEntitiesDirectly()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<DestroySystem>(new SystemConfig { DirectStructuralChanges = true });
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(0, world.GetEntityCount());
    }

    [Fact]
    public void StructuralSystem_CanAddComponentDirectly()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entity = world.CreateEntity();
        AddComponentSystem.Target = entity;
        world.AddDefaultFrameSystem<AddComponentSystem>(new SystemConfig { DirectStructuralChanges = true });
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(new TestTag(), world.GetComponent<TestTag>(entity));
    }

    [Fact]
    public void NonStructuralSystem_CreateEntity_Throws()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<IllegalSpawnSystem>();
        world.InitializeSystems();
        world.StartSystems();

        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        var inner = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("DirectStructuralChanges", inner.Message);
    }

    [Fact]
    public void NonStructuralSystem_AddComponent_Throws()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entity = world.CreateEntity();
        IllegalAddComponentSystem.Target = entity;
        world.AddDefaultFrameSystem<IllegalAddComponentSystem>();
        world.InitializeSystems();
        world.StartSystems();

        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public void NonStructuralSystem_CommandBuffer_StillWorks()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<BufferCreateSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(1, world.GetEntityCount());
    }

    [Fact]
    public void StructuralSystem_DefaultsToRunBeforeNormalSystems()
    {
        Order.Clear();
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderNormalSystem>();
        world.AddDefaultFrameSystem<OrderStructSystem>(new SystemConfig { DirectStructuralChanges = true });
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(new[] { "Struct", "Normal" }, Order);
        Assert.Equal(1, world.GetEntityCount());
    }

    [Fact]
    public void StructuralSystem_RunBeforeNormalSystem_StillWorks()
    {
        Order.Clear();
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderNormalSystem>();
        world.AddDefaultFrameSystem<OrderStructSystem>(new SystemConfig
        {
            DirectStructuralChanges = true,
            RunBeforeSystems = new[] { typeof(OrderNormalSystem) }
        });
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(new[] { "Normal", "Struct" }, Order);
        Assert.Equal(1, world.GetEntityCount());
    }

    [Fact]
    public void RunAfterSystems_OrderRespected()
    {
        Order.Clear();
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderSystemB>();
        world.AddDefaultFrameSystem<OrderSystemA>(new SystemConfig { RunAfterSystems = new[] { typeof(OrderSystemB) } });
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(new[] { "A", "B" }, Order);
    }

    [Fact]
    public void RunBeforeSystems_OrderRespected()
    {
        Order.Clear();
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderSystemA>(new SystemConfig { RunBeforeSystems = new[] { typeof(OrderSystemB) } });
        world.AddDefaultFrameSystem<OrderSystemB>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.Equal(new[] { "B", "A" }, Order);
    }

    [Fact]
    public void CycleInOrdering_ThrowsWithCyclePath()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderSystemA>(new SystemConfig { RunBeforeSystems = new[] { typeof(OrderSystemB) } });
        world.AddDefaultFrameSystem<OrderSystemB>(new SystemConfig { RunBeforeSystems = new[] { typeof(OrderSystemC) } });
        world.AddDefaultFrameSystem<OrderSystemC>(new SystemConfig { RunBeforeSystems = new[] { typeof(OrderSystemA) } });

        var ex = Assert.Throws<InvalidOperationException>(() => world.InitializeSystems());
        Assert.Contains("循环依赖", ex.Message);
        Assert.Contains("→", ex.Message);
    }

    [Fact]
    public void MissingOrderReference_Throws()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderSystemA>(new SystemConfig { RunBeforeSystems = new[] { typeof(OrderSystemB) } });

        var ex = Assert.Throws<InvalidOperationException>(() => world.InitializeSystems());
        Assert.Contains("未注册", ex.Message);
    }

    [Fact]
    public void DuplicateSystemRegistration_Throws()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderSystemA>();
        world.AddDefaultFrameSystem<OrderSystemA>();

        var ex = Assert.Throws<InvalidOperationException>(() => world.InitializeSystems());
        Assert.Contains("重复注册", ex.Message);
    }

    [Fact]
    public void AddSystemAfterInitialize_RevalidatesOrder()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<OrderSystemA>();
        world.InitializeSystems();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            world.AddDefaultFrameSystem<OrderSystemB>(new SystemConfig { RunAfterSystems = new[] { typeof(OrderSystemC) } }));
        Assert.Contains("未注册", ex.Message);
    }

    [Fact]
    public void StructuralSystem_AddComponentsMultiple_SingleMigration()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entity = world.CreateEntity();
        MultiAddSystem.Target = entity;
        world.AddDefaultFrameSystem<MultiAddSystem>(new SystemConfig { DirectStructuralChanges = true });
        world.InitializeSystems();
        world.StartSystems();

        ulong before = world.SVManager.StructureVersion;
        world.Update(1f / 60f);

        Assert.Equal(before + 1, world.SVManager.StructureVersion);
        Assert.Equal(new TestPosition(), world.GetComponent<TestPosition>(entity));
        Assert.Equal(new TestVelocity(), world.GetComponent<TestVelocity>(entity));
    }

    [Fact]
    public void StructuralSystem_CreateEntityWithTwoComponents_SingleVersionIncrement()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.AddDefaultFrameSystem<MultiCreateSystem>(new SystemConfig { DirectStructuralChanges = true });
        world.InitializeSystems();
        world.StartSystems();

        ulong before = world.SVManager.StructureVersion;
        world.Update(1f / 60f);

        Assert.Equal(before + 1, world.SVManager.StructureVersion);
        Assert.Equal(1, world.GetEntityCount());
    }

    [Fact]
    public void Lookup_FollowsEntityMigration_StillReadsComponents()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        var lookup = world.GetEntityComponentLookup(entity);

        world.AddComponent<TestVelocity>(entity);

        Assert.True(lookup.TryGetComponent<TestPosition>(out var position));
        Assert.Equal(1, position.X);
        Assert.Equal(2, position.Y);
    }

    [Fact]
    public void Lookup_AfterEntityDestroy_ThrowsInvalid()
    {
        using var world = new World();
        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 2 });
        var lookup = world.GetEntityComponentLookup(entity);

        world.DestroyEntity(entity);

        Assert.False(lookup.TryGetComponent<TestPosition>(out _));
        var ex = Assert.Throws<InvalidOperationException>(() => lookup.GetComponent<TestPosition>());
        Assert.Contains("已失效", ex.Message);
    }
}
