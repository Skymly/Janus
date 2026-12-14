// Host integration collections share the process pool for both ends of loopback
// RPC, blocking client calls and child-process supervision. Leave workers for I/O
// when the solution runs the other four test assemblies concurrently.
[assembly: Xunit.CollectionBehavior(MaxParallelThreads = 6)]
