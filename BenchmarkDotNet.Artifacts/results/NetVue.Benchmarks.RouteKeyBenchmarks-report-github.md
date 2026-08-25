```

BenchmarkDotNet v0.14.0, Windows 11 (10.0.26200.9168)
12th Gen Intel Core i7-12800H, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.302
  [Host]     : .NET 10.0.10 (10.0.1026.32716), X64 RyuJIT AVX2
  Job-LSSTFW : .NET 10.0.10 (10.0.1026.32716), X64 RyuJIT AVX2

IterationCount=15  WarmupCount=5  

```
| Method                                                            | Mean      | Error     | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|------------------------------------------------------------------ |----------:|----------:|----------:|------:|--------:|----------:|------------:|
| &#39;Verb: hash the string, OrdinalIgnoreCase (today)&#39;                |  33.87 ns |  6.205 ns |  5.804 ns |  1.03 |    0.24 |         - |          NA |
| &#39;Verb: length + discriminating char&#39;                              |  18.47 ns |  4.156 ns |  3.888 ns |  0.56 |    0.15 |         - |          NA |
| &#39;Verb: 64-bit load + compare&#39;                                     |  18.56 ns |  2.611 ns |  2.443 ns |  0.56 |    0.12 |         - |          NA |
| &#39;Lookup: (string, string) key, both hashed IgnoreCase&#39;            | 202.15 ns | 26.174 ns | 24.483 ns |  6.13 |    1.24 |         - |          NA |
| &#39;Lookup: (Verb, string) key, verb parsed then compared as a byte&#39; | 174.84 ns | 19.039 ns | 17.809 ns |  5.30 |    1.01 |         - |          NA |
