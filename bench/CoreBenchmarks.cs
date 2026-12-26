using BenchmarkDotNet.Attributes;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using ExtenderApp.ECS.Systems.Parallels;

namespace RelationBench;

internal struct Position
{
    public float X;
}

internal struct Velocity
{
    public float X;
}

/// <summary>
/// 常见组件访问与查询路径。数据初始化在基准计时以外完成。
/// </summary>
[MemoryDiagnoser]
public class CoreBenchmarks : BenchmarkParameters
{
    private World _componentWorld = null!;
    private Entity[] _positionEntities = null!;
    private EntityQuery<Position> _positionQuery;
    private World _twoComponentWorld = null!;
    private EntityQuery<Position, Velocity> _twoComponentQuery;
    private World _filterWorld = null!;
    private EntityQuery<Position> _withoutVelocityQuery;

    [GlobalSetup]
    public void Setup()
    {
        _componentWorld = new World(WorldOptions.Lightweight);
        _positionEntities = new Entity[EntityCount];
        for (int i = 0; i < EntityCount; i++)
            _positionEntities[i] = _componentWorld.CreateEntity(new Position { X = i });
        _positionQuery = _componentWorld.Query<Position>();

        _twoComponentWorld = new World(WorldOptions.Lightweight);
        for (int i = 0; i < EntityCount; i++)
            _twoComponentWorld.CreateEntity(new Position { X = i }, new Velocity { X = 1 });
        _twoComponentQuery = _twoComponentWorld.Query<Position, Velocity>();

        _filterWorld = new World(WorldOptions.Lightweight);
        for (int i = 0; i < EntityCount; i++)
        {
            if ((i & 1) == 0)
                _filterWorld.CreateEntity(new Position { X = i });
            else
                _filterWorld.CreateEntity(new Position { X = i }, new Velocity { X = 1 });
        }
        _withoutVelocityQuery = _filterWorld.QueryBuilder()
            .WithAll<Position>()
            .WithNone<Velocity>()
            .Build<Position>();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _filterWorld.Dispose();
        _twoComponentWorld.Dispose();
        _componentWorld.Dispose();
    }

    [Benchmark]
    public int BuildQueryAndCount() => _componentWorld.Query<Position>().Count;

    [Benchmark]
    public float GetComponentLoop()
    {
        float sum = 0;
        for (int i = 0; i < EntityCount; i++)
            sum += _componentWorld.GetComponent<Position>(_positionEntities[i]).X;
        return sum;
    }

    [Benchmark]
    public int SetComponentLoop()
    {
        for (int i = 0; i < EntityCount; i++)
            _componentWorld.SetComponent(_positionEntities[i], new Position { X = i + 1 });
        return EntityCount;
    }

    [Benchmark]
    public float QuerySingleComponentReadWrite()
    {
        float sum = 0;
        foreach (var row in _positionQuery)
        {
            row.Deconstruct(out RefRW<Position> position);
            position.Value.X += 1;
            sum += position.Value.X;
        }
        return sum;
    }

    [Benchmark]
    public float QueryTwoComponentsReadWrite()
    {
        float sum = 0;
        foreach (var row in _twoComponentQuery)
        {
            row.Deconstruct(out RefRW<Position> position, out RefRW<Velocity> velocity);
            position.Value.X += velocity.Value.X;
            sum += position.Value.X;
        }
        return sum;
    }

    [Benchmark]
    public float QueryWithNoneReadWrite()
    {
        float sum = 0;
        foreach (var row in _withoutVelocityQuery)
        {
            row.Deconstruct(out RefRW<Position> position);
            position.Value.X += 1;
            sum += position.Value.X;
        }
        return sum;
    }

    [Benchmark]
    public int AddRemoveComponentRoundTrip()
    {
        for (int i = 0; i < EntityCount; i++)
            _componentWorld.AddComponent(_positionEntities[i], new Velocity { X = 1 });
        for (int i = 0; i < EntityCount; i++)
            _componentWorld.RemoveComponent<Velocity>(_positionEntities[i]);
        return EntityCount;
    }
}

internal struct FiftyComponentRelation
{
}

/// <summary>
/// 测量 50 列 Archetype 的单列/八列遍历及关系迁移成本。
/// </summary>
[MemoryDiagnoser]
public class FiftyComponentBenchmarks : BenchmarkParameters
{
    private World _world = null!;
    private Entity[] _entities = null!;
    private Entity _target;
    private RelationType _relationType;
    private EntityQuery<C1> _oneColumnQuery;
    private EntityQuery<C1, C2, C3, C4, C5, C6, C7, C8> _eightColumnQuery;

    [GlobalSetup]
    public void Setup()
    {
        _world = new World(WorldOptions.Lightweight);
        _entities = new Entity[EntityCount];
        _relationType = RelationType.Create<FiftyComponentRelation>();
        for (int i = 0; i < EntityCount; i++)
            _entities[i] = _world.CreateEntity(ComponentsGen.Mask50);

        _target = _world.CreateEntity();
        _oneColumnQuery = _world.Query<C1>();
        _eightColumnQuery = _world.Query<C1, C2, C3, C4, C5, C6, C7, C8>();
    }

    [GlobalCleanup]
    public void Cleanup() => _world.Dispose();

    [Benchmark]
    public int BuildOneColumnQueryAndCount() => _world.Query<C1>().Count;

    [Benchmark]
    public float QueryOneColumnReadWrite()
    {
        float sum = 0;
        foreach (var row in _oneColumnQuery)
        {
            row.Deconstruct(out RefRW<C1> c1);
            c1.Value.A += 1;
            sum += c1.Value.A;
        }
        return sum;
    }

    [Benchmark]
    public float QueryEightColumnsReadWrite()
    {
        float sum = 0;
        foreach (var row in _eightColumnQuery)
        {
            row.Deconstruct(
                out RefRW<C1> c1,
                out RefRW<C2> c2,
                out RefRW<C3> c3,
                out RefRW<C4> c4,
                out RefRW<C5> c5,
                out RefRW<C6> c6,
                out RefRW<C7> c7,
                out RefRW<C8> c8);
            c1.Value.A += 1;
            c2.Value.A += 1;
            c3.Value.A += 1;
            c4.Value.A += 1;
            c5.Value.A += 1;
            c6.Value.A += 1;
            c7.Value.A += 1;
            c8.Value.A += 1;
            sum += c1.Value.A + c2.Value.A + c3.Value.A + c4.Value.A +
                   c5.Value.A + c6.Value.A + c7.Value.A + c8.Value.A;
        }
        return sum;
    }

    [Benchmark]
    public int AddRemoveRelationRoundTrip()
    {
        for (int i = 0; i < EntityCount; i++)
            _world.AddRelation(_entities[i], _relationType, _target);
        for (int i = 0; i < EntityCount; i++)
            _world.RemoveRelation(_entities[i], _relationType);
        return EntityCount;
    }
}

/// <summary>
/// 对比逐个与批量创建空实体；World 构造和释放均计入完整创建场景。
/// </summary>
[MemoryDiagnoser]
public class EntityCreationBenchmarks : BenchmarkParameters
{
    [Benchmark]
    public int CreateIndividually()
    {
        using var world = new World(WorldOptions.Lightweight);
        for (int i = 0; i < EntityCount; i++)
            world.CreateEntity();
        return world.GetEntityCount();
    }

    [Benchmark]
    public int CreateInBatch()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entities = new Entity[EntityCount];
        world.CreateEntity(entities);
        return world.GetEntityCount();
    }
}

internal struct BenchRelation
{
}

internal struct BenchSecondaryRelation { }

/// <summary>
/// 关系目标读写与按目标枚举。每个基准的状态在迭代开始前恢复。
/// </summary>
[MemoryDiagnoser]
public class RelationOperationBenchmarks : BenchmarkParameters
{
    private World _mutationWorld = null!;
    private Entity _mutationTarget;
    private Entity[] _mutationEntities = null!;
    private World _queryWorld = null!;
    private Entity[] _queryEntities = null!;
    private Entity _target;
    private Entity _otherTarget;
    private RelationType _relationType;

    [GlobalSetup]
    public void Setup()
    {
        _mutationWorld = new World(WorldOptions.Lightweight);
        _mutationEntities = new Entity[EntityCount];
        _queryWorld = new World(WorldOptions.Lightweight);
        _queryEntities = new Entity[EntityCount];
        _relationType = RelationType.Create<BenchRelation>();
        for (int i = 0; i < EntityCount; i++)
        {
            _mutationEntities[i] = _mutationWorld.CreateEntity(new Position { X = i });
            _queryEntities[i] = _queryWorld.CreateEntity(new Position { X = i });
        }
        _mutationTarget = _mutationWorld.CreateEntity();
        _target = _queryWorld.CreateEntity();
        _otherTarget = _queryWorld.CreateEntity();
        for (int i = 0; i < EntityCount; i++)
            _queryWorld.AddRelation(_queryEntities[i], _relationType, _target);
        for (int i = 0; i < EntityCount; i += 2)
            _queryWorld.AddRelation<BenchSecondaryRelation>(_queryEntities[i], _target);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _queryWorld.Dispose();
        _mutationWorld.Dispose();
    }

    [Benchmark]
    public int AddRemoveRoundTrip()
    {
        for (int i = 0; i < EntityCount; i++)
            _mutationWorld.AddRelation(_mutationEntities[i], _relationType, _mutationTarget);
        for (int i = 0; i < EntityCount; i++)
            _mutationWorld.RemoveRelation(_mutationEntities[i], _relationType);
        return EntityCount;
    }

    [Benchmark]
    public int TryGetTargetLoop()
    {
        int found = 0;
        for (int i = 0; i < EntityCount; i++)
        {
            if (_queryWorld.TryGetRelationTarget(_queryEntities[i], _relationType, out _))
                found++;
        }
        return found;
    }

    [Benchmark]
    public int QueryRelationFullHit()
    {
        int count = 0;
        foreach (var entity in _queryWorld.GetEntitiesWithRelation(_relationType, _target))
            count++;
        return count;
    }

    [Benchmark]
    public int QueryRelationZeroHit()
    {
        int count = 0;
        foreach (var entity in _queryWorld.GetEntitiesWithRelation(_relationType, _otherTarget))
            count++;
        return count;
    }

    [Benchmark]
    public int TryGetRelationsLoop()
    {
        int found = 0;
        foreach (var entity in _queryEntities)
            if (_queryWorld.TryGetRelations(entity, _target, out var relations))
                found += relations.RelationCount;
        return found;
    }

    [Benchmark]
    public int QueryIncomingRelations()
    {
        int found = 0;
        foreach (var (_, relations) in _queryWorld.GetIncomingRelations(_target))
            found += relations.RelationCount;
        return found;
    }

    [Benchmark]
    public int QueryAllRelations()
    {
        RelationMask mask = new(_relationType);
        mask.Add<BenchSecondaryRelation>();
        int count = 0;
        foreach (var _ in _queryWorld.GetEntitiesWithAllRelations(mask, _target))
            count++;
        return count;
    }

    [Benchmark]
    public int QueryChildren()
    {
        int count = 0;
        foreach (var _ in _queryWorld.GetChildren(_target))
            count++;
        return count;
    }
}

internal delegate void IncrementPosition(ref Position position);

internal struct IncrementParallelSystem : IParallelSystem
{
    public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
    {
        queryResult.ForEach<IncrementPosition>(static (ref Position position) => position.X += 1);
    }
}

internal struct SubmitIncrementParallelSystem : ISystem
{
    public void OnCreate(ref SystemCreateContext createContext) { }
    public void OnStart() { }
    public void OnUpdate(ref SystemUpdateContext updateContext) => updateContext.AddParallelSystem<IncrementParallelSystem>();
    public void OnStop() { }
    public void OnDestroy() { }
}

internal struct IncrementSerialSystem : ISystem
{
    public void OnCreate(ref SystemCreateContext createContext) { }
    public void OnStart() { }

    public void OnUpdate(ref SystemUpdateContext updateContext)
    {
        foreach (var row in updateContext.Query<Position>())
        {
            row.Deconstruct(out RefRW<Position> position);
            position.Value.X += 1;
        }
    }

    public void OnStop() { }
    public void OnDestroy() { }
}

/// <summary>
/// 每次调用批量驱动 64 帧，比较主线程遍历与两种并行提交策略。
/// </summary>
[MemoryDiagnoser]
public class SystemUpdateBenchmarks : BenchmarkParameters
{
    private const int FramesPerInvocation = 64;
    private const float DeltaTime = 1f / 60f;

    private World _serialWorld = null!;
    private World _safeParallelWorld = null!;

    /// <summary>
    /// 组末等待异步作业的世界。
    /// </summary>
    private World _scheduledWorld = null!;

    /// <summary>
    /// 为串行、同步并行和显式依赖调度准备相同数量的实体。
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        _serialWorld = CreateWorld<IncrementSerialSystem>(EntityCount, WorldOptions.Lightweight);
        _safeParallelWorld = CreateWorld<SubmitIncrementParallelSystem>(EntityCount, new WorldOptions
        {
            ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers,
            ParallelScheduling = WorldParallelSchedulingMode.SafeSynchronous,
        });
        _scheduledWorld = CreateWorld<SubmitIncrementParallelSystem>(EntityCount, new WorldOptions
        {
            ParallelJobs = WorldParallelJobsMode.GlobalSharedWorkers,
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });
    }

    /// <summary>
    /// 释放三种调度模式各自使用的世界。
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        _scheduledWorld.Dispose();
        _safeParallelWorld.Dispose();
        _serialWorld.Dispose();
    }

    [Benchmark(OperationsPerInvoke = FramesPerInvocation)]
    public int SerialSystemUpdate()
    {
        for (int i = 0; i < FramesPerInvocation; i++)
            _serialWorld.Update(DeltaTime);
        return _serialWorld.GetEntityCount();
    }

    [Benchmark(OperationsPerInvoke = FramesPerInvocation)]
    public int SafeSynchronousParallelUpdate()
    {
        for (int i = 0; i < FramesPerInvocation; i++)
            _safeParallelWorld.Update(DeltaTime);
        return _safeParallelWorld.GetEntityCount();
    }

    /// <summary>
    /// 测量显式依赖调度下每帧的并行更新成本。
    /// </summary>
    /// <returns>更新后的实体数量。</returns>
    [Benchmark(OperationsPerInvoke = FramesPerInvocation)]
    public int DependencyScheduledParallelUpdate()
    {
        for (int i = 0; i < FramesPerInvocation; i++)
            _scheduledWorld.Update(DeltaTime);
        return _scheduledWorld.GetEntityCount();
    }

    private static World CreateWorld<TSystem>(int entityCount, WorldOptions options)
        where TSystem : ISystem, new()
    {
        var world = new World(options);
        world.AddDefaultFrameSystem<TSystem>();
        world.InitializeSystems();
        world.StartSystems();
        for (int i = 0; i < entityCount; i++)
            world.CreateEntity(new Position { X = i });
        return world;
    }
}
