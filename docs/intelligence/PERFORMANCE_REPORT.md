# Scanner and intelligence performance

Windows x64 build 26300, 13th Gen Intel Core i5-13400F, 16 logical processors. Debug CLI binaries ran as fresh processes against the same synthetic mixed tree. The benchmark alternated run order. The tree had 30,246 files with 224 generated .NET fixtures, a Playwright distribution, Node packages, Flutter, Dart, Python and Maven. Use `benchmarks/Compare-DiscoveryV2.ps1` to reproduce.

| Metric | Previous local CLI | Discovery v2 |
| --- | ---: | ---: |
| Raw project records | 236 | 6 |
| Elapsed times, ms | 12,873 / 10,833 / 10,650 | 4,068 / 4,134 / 2,670 |
| Median elapsed | 10.83 s | 4.07 s |
| File entries | 30,246 | 30,246 |
| Logical and unique logical bytes | 61,442,907 each | 61,442,907 each |
| Allocated bytes | 122,884,128 | 122,884,128 |
| Proposals / warnings | 2 / 0 | 2 / 0 |

The middle v2 internal scan measured 3,376 ms, 8,959 files/s and 95 directories/s. Enumeration took 2,845 ms, explicit metadata 107 ms, inventory and storage accounting 74 ms, manifest detection 118 ms, grouping 37 ms and providers 142 ms. Timings overlap where a phase calls the filesystem. The run saw 320 directories and recorded 322 directory enumeration calls, 1,103 explicit metadata calls and zero repeated recursive root walks. Windows metadata work inside enumeration is included in enumeration time. The old executable exposed no phase timings. v2 process peak working set was 61.6 MB in the middle run and managed allocation was 43.6 MB. The original shallow .NET benchmark was run separately before changes and is recorded in the final report.

The experimental training tool build folder was 75,228,290 bytes including ML.NET and native libraries for supported RIDs. Product scoring has zero external model runtime dependencies. The two portable models were 10,276 and 10,268 bytes, loaded in 12.23 and 9.44 ms, and used 2.74 and 2.49 ms for 1,000 cached-vector classifications. The training process working set deltas across loading, evaluation and timing were 258,048 and 299,008 bytes, with 129,384 and 131,104 managed bytes allocated. The process had already loaded the training libraries. These are timing observations, with no isolated inference-process memory guarantee. Feature extraction is timed separately in diagnostics.

The exact Windows scan still opens files for identity and allocated size. No fast estimated accounting mode is shipped. Further improvements should measure a native enumeration strategy against hard-link, reparse, racing-entry and partial-coverage behavior before changing the exact default.
