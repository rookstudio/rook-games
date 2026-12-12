using Xunit;

// UAssetAPI extracts its embedded repak_bind native library into the test output directory on
// first use. Parallel test collections can race that first extraction and leave a truncated .so
// that crashes the test host. The DRG suite is small; run it serially so the native bootstrap has
// one owner.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
