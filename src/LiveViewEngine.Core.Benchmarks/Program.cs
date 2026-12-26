using BenchmarkDotNet.Running;
using LiveViewEngine.Core.Benchmarks;

BenchmarkSwitcher.FromAssembly(typeof(ViewEngineBenchmarks).Assembly).Run(args);
