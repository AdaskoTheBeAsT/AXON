```

BenchmarkDotNet v0.16.0-preview.2, Windows 11 (10.0.26300.9974)
13th Gen Intel Core i9-13980HX 2.42GHz, 1 CPU, 32 logical and 24 physical cores
Memory: 127.7 GB Total, 91.98 GB Available
.NET SDK 11.0.100
  [Host]   : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3
  ShortRun : .NET 11.0.0 (11.0.0, 11.0.26.53018), X64 RyuJIT x86-64-v3

Job=ShortRun  IterationCount=8  LaunchCount=1  
WarmupCount=3  

```
| Method                                                 | Mean      | Error     | StdDev    | Ratio        | RatioSD | Rank | Gen0   | Gen1   | Gen2   | Allocated | Alloc Ratio |
|------------------------------------------------------- |----------:|----------:|----------:|-------------:|--------:|-----:|-------:|-------:|-------:|----------:|------------:|
| &#39;v1 SER: Pure C# string (SG, alloc)&#39;                   | 40.894 μs | 1.0128 μs | 0.5297 μs | 1.96x slower |   0.03x |    2 | 1.0986 |      - |      - |   63880 B |          NA |
| &#39;v1 SER: Pure C# Utf8String (SG, alloc)&#39;               | 28.021 μs | 0.4562 μs | 0.2386 μs | 1.35x slower |   0.02x |    2 | 1.0986 |      - |      - |   63880 B |          NA |
| &#39;v1 SER: Pure C# Utf8String (SG, reuse buf)&#39;           | 20.833 μs | 0.4197 μs | 0.2195 μs |     baseline |         |    2 |      - |      - |      - |         - |          NA |
| &#39;v1 SER: Pure C# Utf8String struct (SG, reuse buf)&#39;    | 20.656 μs | 0.3787 μs | 0.1981 μs | 1.01x faster |   0.01x |    2 |      - |      - |      - |         - |          NA |
| &#39;v1 SER: C# + ASM Wrapper (class, scratch)&#39;            | 31.725 μs | 0.7249 μs | 0.3792 μs | 1.52x slower |   0.02x |    2 |      - |      - |      - |         - |          NA |
| &#39;v1 SER: C# + ASM Wrapper (struct, scratch)&#39;           | 31.556 μs | 0.7294 μs | 0.3815 μs | 1.51x slower |   0.02x |    2 |      - |      - |      - |         - |          NA |
| &#39;v1 PARSE: Pure C# string (SG)&#39;                        | 95.617 μs | 0.9050 μs | 0.4733 μs | 4.59x slower |   0.05x |    4 | 3.0518 | 0.6104 |      - |  241712 B |          NA |
| &#39;v1 PARSE: Pure C# Utf8String (SG, zero-copy)&#39;         | 35.550 μs | 0.6236 μs | 0.3261 μs | 1.71x slower |   0.02x |    2 | 1.3428 | 0.1221 |      - |  104056 B |          NA |
| &#39;v1 PARSE: Pure C# Utf8String struct (SG, zero-GC)&#39;    | 22.196 μs | 0.8512 μs | 0.4452 μs | 1.07x slower |   0.02x |    2 |      - |      - |      - |         - |          NA |
| &#39;v1 PARSE: C# + ASM Wrapper (class, zero-copy)&#39;        | 24.384 μs | 0.2626 μs | 0.1373 μs | 1.17x slower |   0.01x |    2 | 1.3428 | 0.1526 |      - |  104056 B |          NA |
| &#39;v1 PARSE: C# + ASM Wrapper (struct, zero-GC)&#39;         | 16.176 μs | 0.5736 μs | 0.3000 μs | 1.29x faster |   0.03x |    2 |      - |      - |      - |         - |          NA |
| &#39;BinV3 ENC: Pure C# string (SG, alloc)&#39;                | 31.082 μs | 0.3214 μs | 0.1681 μs | 1.49x slower |   0.02x |    2 | 1.1597 | 0.0610 | 0.0610 |   63753 B |          NA |
| &#39;BinV3 ENC: Pure C# Utf8String (SG, alloc)&#39;            | 17.332 μs | 0.2171 μs | 0.1136 μs | 1.20x faster |   0.01x |    2 | 1.1292 |      - |      - |   63760 B |          NA |
| &#39;BinV3 ENC: Pure C# Utf8String (SG, reuse buf)&#39;        | 10.132 μs | 0.1327 μs | 0.0589 μs | 2.06x faster |   0.02x |    1 |      - |      - |      - |         - |          NA |
| &#39;BinV3 ENC: Pure C# Utf8String struct (SG, reuse buf)&#39; |  9.510 μs | 0.2254 μs | 0.1001 μs | 2.19x faster |   0.03x |    1 |      - |      - |      - |         - |          NA |
| &#39;BinV3 ENC: C# + ASM Wrapper (class, alloc)&#39;           | 17.284 μs | 0.1341 μs | 0.0701 μs | 1.21x faster |   0.01x |    2 | 1.0376 |      - |      - |   63728 B |          NA |
| &#39;BinV3 ENC: C# + ASM Wrapper (class, scratch)&#39;         | 10.717 μs | 0.1881 μs | 0.0835 μs | 1.94x faster |   0.02x |    1 |      - |      - |      - |         - |          NA |
| &#39;BinV3 DEC: Pure C# string (SG)&#39;                       | 65.542 μs | 0.9832 μs | 0.5142 μs | 3.15x slower |   0.04x |    3 | 3.0518 | 0.6104 |      - |  240376 B |          NA |
| &#39;BinV3 DEC: Pure C# Utf8String (SG, zero-copy)&#39;        | 24.962 μs | 0.5532 μs | 0.2893 μs | 1.20x slower |   0.02x |    2 | 1.3428 | 0.1526 |      - |  104056 B |          NA |
| &#39;BinV3 DEC: Pure C# Utf8String struct (SG, zero-GC)&#39;   | 16.065 μs | 2.6262 μs | 1.3735 μs | 1.30x faster |   0.10x |    2 |      - |      - |      - |         - |          NA |
| &#39;BinV3 DEC: C# + ASM Wrapper (class, zero-copy)&#39;       | 21.287 μs | 0.7764 μs | 0.4061 μs | 1.02x slower |   0.02x |    2 | 1.3428 | 0.1526 |      - |  104056 B |          NA |
| &#39;BinV3 DEC: C# + ASM Wrapper (struct, zero-GC)&#39;        | 12.438 μs | 3.3722 μs | 1.7637 μs | 1.70x faster |   0.21x |    1 |      - |      - |      - |         - |          NA |
