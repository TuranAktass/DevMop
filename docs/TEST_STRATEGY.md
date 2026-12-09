# Test strategy

Unit, provider, filesystem integration, Windows security and E2E tests. Isolated temporary sandbox only. Cover prefix collision, traversal, junctions, symlink loops/replacement, hard links, tracked/protected descendants, nested projects, stale/altered plans, file changes, locks, concurrent hosts, interrupted journals, manifest write failure, hash mismatch, restore overwrite and shell argument injection. Benchmark streaming scan and memory on synthetic large trees. No performance claims before measurement.

Use `tests/DevMop.Testing/TempSandbox.cs` for filesystem fixtures. It creates a unique root under the OS temporary directory, rejects paths outside that root, and cleans up without following reparse points. Architecture tests assert the production project dependency graph. Do not use real developer projects or caches as test fixtures.

Use `dotnet test DevMop.sln --no-build --filter Category=Security` to rerun the cleanup and process safety fixtures on Windows. The Recycle Bin dispatch tests use a fixture adapter. Validate the native Shell operation only in an isolated Windows test environment.
