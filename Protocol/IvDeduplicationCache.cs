using System.Buffers.Binary;

namespace SICOTAM.Protocol;

/// <summary>
/// Caché anti-bucle en RAM para IVs AES-256-GCM de 12 bytes con vigencia TTL monotónica.
/// Usa clave por valor (12 B exactos) y reloj monotónico (Environment.TickCount64),
/// evitando asignaciones en el hot path de recepción/puenteo RF <-> WAN.
/// </summary>
public sealed class IvDeduplicationCache
{
    private const int DefaultMaxEntries = 4096;

    private readonly object _sync = new();
    private readonly Dictionary<IvKey, long> _entries = [];
    private readonly long _ttlMs;
    private readonly int _maxEntries;

    public IvDeduplicationCache(
        int ttlSeconds = ItdlConstants.IvDeduplicationCacheTtlSeconds,
        int maxEntries = DefaultMaxEntries)
    {
        _ttlMs = Math.Max(1, ttlSeconds) * 1000L;
        _maxEntries = Math.Max(64, maxEntries);
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Intenta registrar un IV de 12 bytes. Devuelve <see langword="true"/> si es nuevo (o expiró su TTL)
    /// y queda registrado; devuelve <see langword="false"/> si ya fue visto dentro del TTL vigente (duplicado/bucle).
    /// </summary>
    public bool TryRegister(ReadOnlySpan<byte> iv)
    {
        if (iv.Length != ItdlConstants.IvSize)
            return false;

        IvKey key = IvKey.FromSpan(iv);
        long nowMs = Environment.TickCount64;

        lock (_sync)
        {
            if (_entries.TryGetValue(key, out long seenAtMs) && (nowMs - seenAtMs) < _ttlMs)
            {
                return false;
            }

            if (_entries.Count >= _maxEntries)
            {
                PruneExpiredLocked(nowMs);
                if (_entries.Count >= _maxEntries)
                {
                    EvictOldestHalfLocked();
                }
            }

            _entries[key] = nowMs;
            return true;
        }
    }

    /// <summary>
    /// Extrae el IV de 12 bytes desde una trama ITDL validada (offset 8..20) e intenta registrarlo.
    /// </summary>
    public bool TryRegisterFromFrame(ReadOnlySpan<byte> rawFrame)
    {
        if (rawFrame.Length < ItdlConstants.AadHeaderSize + ItdlConstants.IvSize)
            return false;

        return TryRegister(rawFrame.Slice(ItdlConstants.AadHeaderSize, ItdlConstants.IvSize));
    }

    /// <summary>
    /// Elimina todas las entradas cuyo TTL haya expirado. Seguro para llamar desde el barrido de 1 s.
    /// </summary>
    public int PruneExpired()
    {
        long nowMs = Environment.TickCount64;
        lock (_sync)
        {
            return PruneExpiredLocked(nowMs);
        }
    }

    /// <summary>
    /// Limpia por completo la caché (al detener transporte, cambiar modo o rotar Plan CSV).
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    private int PruneExpiredLocked(long nowMs)
    {
        if (_entries.Count == 0)
            return 0;

        List<IvKey>? expired = null;
        foreach (KeyValuePair<IvKey, long> kv in _entries)
        {
            if ((nowMs - kv.Value) >= _ttlMs)
            {
                expired ??= [];
                expired.Add(kv.Key);
            }
        }

        if (expired is null)
            return 0;

        foreach (IvKey key in expired)
        {
            _entries.Remove(key);
        }

        return expired.Count;
    }

    private void EvictOldestHalfLocked()
    {
        if (_entries.Count == 0)
            return;

        int targetRemove = Math.Max(1, _entries.Count / 2);
        foreach (IvKey key in _entries.OrderBy(kv => kv.Value).Take(targetRemove).Select(kv => kv.Key).ToArray())
        {
            _entries.Remove(key);
        }
    }

    private readonly record struct IvKey(ulong High, uint Low)
    {
        public static IvKey FromSpan(ReadOnlySpan<byte> iv)
        {
            ulong high = BinaryPrimitives.ReadUInt64LittleEndian(iv[..8]);
            uint low = BinaryPrimitives.ReadUInt32LittleEndian(iv.Slice(8, 4));
            return new IvKey(high, low);
        }
    }
}
