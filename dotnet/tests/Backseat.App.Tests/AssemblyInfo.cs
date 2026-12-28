using Xunit;

// WPF STA tests share one Application.Current and ThemePaletteService global
// resource dictionary on the process-wide STA dispatcher. Run collections
// serially so theme switches and dispatcher pumps never race across tests.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
