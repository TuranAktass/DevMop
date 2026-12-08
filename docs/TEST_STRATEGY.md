# Test strategy

Unit, provider, filesystem integration, Windows security and E2E tests. Isolated temporary sandbox only. Cover prefix collision, traversal, junctions, symlink loops/replacement, hard links, tracked/protected descendants, nested projects, stale/altered plans, file changes, locks, concurrent hosts, interrupted journals, manifest write failure, hash mismatch, restore overwrite and shell argument injection. Benchmark streaming scan and memory on synthetic large trees. No performance claims before measurement.
