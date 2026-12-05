```

BenchmarkDotNet v0.16.0-preview.2, Windows 11 (10.0.26300.9974)
13th Gen Intel Core i9-13980HX 2.42GHz, 1 CPU, 32 logical and 24 physical cores
Memory: 127.7 GB Total, 92.1 GB Available
.NET SDK 11.0.100
  [Host]   : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
  ShortRun : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3

Job=ShortRun  IterationCount=8  LaunchCount=1  
WarmupCount=3  

```
| Method                                                   | Mean      | Error     | StdDev   | Rank | Allocated |
|--------------------------------------------------------- |----------:|----------:|---------:|-----:|----------:|
| &#39;CountRows (64KB): Pure C# Span.Count&#39;                   | 685.84 ns | 10.801 ns | 5.649 ns |    7 |         - |
| &#39;CountRows (64KB): ASM AVX2 (Axon.Native)&#39;               | 636.35 ns |  6.906 ns | 3.066 ns |    7 |         - |
| &#39;DeltaVarInt32 Enc (1K): Pure C# Scalar&#39;                 | 476.19 ns |  5.766 ns | 3.016 ns |    6 |         - |
| &#39;DeltaVarInt32 Enc (1K): Pure C# SIMD (AxonSimdKernels)&#39; | 230.08 ns |  2.433 ns | 1.273 ns |    4 |         - |
| &#39;DeltaVarInt32 Enc (1K): ASM x64 (Axon.Native)&#39;          | 110.84 ns |  1.607 ns | 0.714 ns |    2 |         - |
| &#39;DeltaVarInt32 Dec (1K): Pure C# Scalar&#39;                 | 674.72 ns |  2.807 ns | 1.246 ns |    7 |         - |
| &#39;DeltaVarInt32 Dec (1K): Pure C# SIMD (AxonSimdKernels)&#39; | 327.59 ns |  3.447 ns | 1.530 ns |    5 |         - |
| &#39;DeltaVarInt32 Dec (1K): ASM x64 (Axon.Native)&#39;          | 189.39 ns |  1.264 ns | 0.561 ns |    3 |         - |
| &#39;PackBooleans (1K): Pure C# Scalar&#39;                      | 582.58 ns |  4.273 ns | 2.235 ns |    7 |         - |
| &#39;PackBooleans (1K): Pure C# SIMD (AxonSimdKernels)&#39;      |  18.18 ns |  0.150 ns | 0.067 ns |    1 |         - |
| &#39;PackBooleans (1K): ASM AVX2 (Axon.Native)&#39;              |  12.25 ns |  0.152 ns | 0.067 ns |    1 |         - |
| &#39;UnpackBooleans (1K): Pure C# Scalar&#39;                    | 374.48 ns |  3.386 ns | 1.771 ns |    5 |         - |
| &#39;UnpackBooleans (1K): Pure C# SIMD (AxonSimdKernels)&#39;    |  16.61 ns |  0.373 ns | 0.195 ns |    1 |         - |
| &#39;UnpackBooleans (1K): ASM x64 (Axon.Native)&#39;             |  14.42 ns |  0.105 ns | 0.055 ns |    1 |         - |
