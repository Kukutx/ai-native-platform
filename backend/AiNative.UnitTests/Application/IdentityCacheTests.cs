using AiNative.Application.Platform;
using Microsoft.Extensions.Caching.Memory;

namespace AiNative.UnitTests.Application;

public sealed class IdentityCacheTests : IDisposable
{
    private readonly MemoryCache _memory = new(new MemoryCacheOptions());
    private readonly IdentityCache _cache;

    public IdentityCacheTests() => _cache = new IdentityCache(_memory);

    public void Dispose() => _memory.Dispose();

    [Fact]
    public void Keeps_what_was_read_when_nothing_was_evicted_meanwhile()
    {
        _cache.Store("a", "old", _cache.Version);

        _cache.TryGet("a", out string? value).Should().BeTrue();
        value.Should().Be("old");
    }

    [Fact]
    public void Evicting_removes_the_named_entries_only()
    {
        _cache.Store("a", "1", _cache.Version);
        _cache.Store("b", "2", _cache.Version);

        _cache.Evict(["a"]);

        _cache.TryGet("a", out string? _).Should().BeFalse();
        _cache.TryGet("b", out string? _).Should().BeTrue();
    }

    [Fact]
    public void A_value_read_before_an_eviction_is_not_stored_after_it()
    {
        var beforeRead = _cache.Version;
        _cache.Evict(["a"]);

        _cache.Store("a", "revoked", beforeRead);

        _cache.TryGet("a", out string? _).Should().BeFalse();
        _cache.Store("a", "current", _cache.Version);
        _cache.TryGet("a", out string? value).Should().BeTrue();
        value.Should().Be("current");
    }
}
