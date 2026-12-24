using Microsoft.Extensions.Caching.Memory;

namespace AiNative.Application.Platform;

/// <summary>
/// 身份与权限的短缓存（每个实例各有一份）。
/// 先查库、后写缓存，中间可能有人撤权：这时查到的旧结果不能写进来，否则撤权之后旧权限还会再用一个周期。
/// 所以查库之前先记下 <see cref="Version"/>，写入时版本变过就放弃，下一次请求重新查库。
/// </summary>
internal sealed class IdentityCache(IMemoryCache cache)
{
    /// <summary>
    /// 清除的广播丢失时，其他实例最多再沿用这么久。
    /// </summary>
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private long _version;

    /// <summary>
    /// 每次清除都会变。整个缓存共用一个版本：撤权很少发生，无关的结果偶尔少缓存一次没有影响。
    /// </summary>
    public long Version => Interlocked.Read(ref _version);

    public bool TryGet<T>(string key, out T? value) => cache.TryGetValue(key, out value);

    public void Store<T>(string key, T? value, long versionBeforeRead)
    {
        lock (_gate)
        {
            if (_version == versionBeforeRead)
            {
                cache.Set(key, value, Duration);
            }
        }
    }

    public void Evict(IEnumerable<string> keys)
    {
        lock (_gate)
        {
            _version++;
            foreach (var key in keys)
            {
                cache.Remove(key);
            }
        }
    }
}
