using BenchmarkDotNet.Running;

// Anchored on a benchmark type rather than on Program: Modern.Web exposes its own `public partial class Program` for
// WebApplicationFactory, and referencing both in one solution made the name ambiguous (CS0436).
BenchmarkSwitcher.FromAssembly(typeof(ConfReg.Bench.Micro.JsonBenchmarks).Assembly).Run(args);
