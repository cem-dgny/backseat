using Xunit;

// These tests exercise real Windows threads, debounce timers, audio capture,
// and speech seams. Running collections in parallel starves the ThreadPool on
// 2-core CI runners, so keep test collections serial for stable timing.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
