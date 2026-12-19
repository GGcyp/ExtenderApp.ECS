using BenchmarkDotNet.Attributes;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Systems;

namespace RelationBench;

[MemoryDiagnoser]
public class LifecycleBenchmarks : BenchmarkParameters
{
    private World _world = null!;
    private Entity[] _entities = null!;
    private Entity _target;

    [IterationSetup]
    public void Setup()
    {
        _world = new World(WorldOptions.Lightweight);
        _world.AddDefaultFrameSystem<BenchmarkPlaybackSystem>();
        _world.InitializeSystems();
        _world.StartSystems();
        _entities = new Entity[EntityCount];
        _world.CreateEntity(_entities);
        _target = _world.CreateEntity();
        foreach (var entity in _entities)
            _world.AddRelation<BenchRelation>(entity, _target);
    }

    [IterationCleanup]
    public void Cleanup() => _world.Dispose();

    [Benchmark]
    public int DestroyBatch()
    {
        _world.DestroyEntity(_entities.AsSpan());
        return _world.GetEntityCount();
    }

    [Benchmark]
    public int DestroyWithIncomingDetach()
    {
        _world.DestroyEntity(_target);
        return _world.GetEntityCount();
    }

    [Benchmark]
    public int DestroyWithCascade()
    {
        _world.DestroyEntity(_target, cascade: true);
        return _world.GetEntityCount();
    }

    [Benchmark]
    public int RecordAndReplayCommands()
    {
        var buffer = _world.CommandBuffer;
        for (int i = 0; i < _entities.Length; i++)
        {
            var entity = _entities[i];
            buffer.AddComponent(entity, new Position { X = i });
            buffer.RemoveRelation<BenchRelation>(entity);
        }
        _world.Update(1f / 60f);
        return _world.Query<Position>().Count;
    }

    [Benchmark]
    public int WorldComponentReadWrite()
    {
        int count = 0;
        for (int i = 0; i < EntityCount; i++)
        {
            _world.SetWorldComponent(new Position { X = i });
            count += (int)_world.GetWorldComponent<Position>().X;
        }
        return count;
    }
}

internal struct BenchmarkPlaybackSystem : ISystem
{
    public void OnCreate(ref SystemCreateContext context) { }
    public void OnStart() { }
    public void OnUpdate(ref SystemUpdateContext context) { }
    public void OnStop() { }
    public void OnDestroy() { }
}
