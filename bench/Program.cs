using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;

namespace RelationBench;

/// <summary>为所有基准提供统一的实体数量，每次运行只选择一个规模。</summary>
public abstract class BenchmarkParameters
{
    internal static int SelectedEntityCount { get; set; } = 10_000;

    /// <summary>当前运行选中的实体数量。</summary>
    public IEnumerable<int> EntityCounts => [SelectedEntityCount];

    [ParamsSource(nameof(EntityCounts))]
    public int EntityCount { get; set; }
}

internal static class Program
{
    /// <summary>默认单轮测量全部基准；可指定实体数量并按名称筛选，不弹出菜单。</summary>
    private static int Main(string[] args)
    {
        var options = args.ToList();
        int index = options.IndexOf("--entities");
        if (index >= 0)
        {
            if (index + 1 >= options.Count ||
                !int.TryParse(options[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
                count <= 0 || options.LastIndexOf("--entities") != index)
            {
                Console.Error.WriteLine("--entities requires one positive integer.");
                return 2;
            }

            BenchmarkParameters.SelectedEntityCount = count;
            options.RemoveRange(index, 2);
        }

        if (!options.Any(arg => arg is "--filter" or "-f" || arg.StartsWith("--filter=", StringComparison.Ordinal)))
            options.AddRange(["--filter", "*"]);

        Console.WriteLine($"Entity count: {BenchmarkParameters.SelectedEntityCount}");
        var config = ManualConfig.Create(DefaultConfig.Instance)
            .AddJob(Job.Dry.WithWarmupCount(0).WithIterationCount(1));
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(options.ToArray(), config);
        return 0;
    }
}
