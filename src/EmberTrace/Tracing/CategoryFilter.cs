using System.Collections.Concurrent;
using EmberTrace.Internal;
using EmberTrace.Metadata;

namespace EmberTrace.Tracing;

internal sealed class CategoryFilter
{
    private readonly HashSet<int>? _disabled;
    private readonly HashSet<int>? _enabled;
    private readonly ConcurrentDictionary<int, int> _idToCategoryId = new();
    private readonly ITraceMetadataProvider _meta;

    public CategoryFilter(ITraceMetadataProvider meta, int[]? enabled, int[]? disabled)
    {
        _meta = meta;

        if (enabled is { Length: > 0 })
            _enabled = new HashSet<int>(enabled);

        if (disabled is { Length: > 0 })
            _disabled = new HashSet<int>(disabled);
    }

    public bool IsActive => _enabled is not null || _disabled is not null;

    public bool Allows(int id)
    {
        if (!IsActive)
            return true;

        var categoryId = ResolveCategoryId(id);

        if (_enabled is not null)
            return _enabled.Contains(categoryId);

        if (_disabled is not null)
            return !_disabled.Contains(categoryId);

        return true;
    }

    private int ResolveCategoryId(int id)
    {
        if (_idToCategoryId.TryGetValue(id, out var categoryId))
            return categoryId;

        // Runtime metadata can be registered after the first event for this id.
        if (!_meta.TryGet(id, out var meta) || string.IsNullOrEmpty(meta.Category))
            return 0;

        categoryId = TraceIds.Category(meta.Category);
        if (_idToCategoryId.Count < 16384)
            _idToCategoryId.TryAdd(id, categoryId);
        return categoryId;
    }
}