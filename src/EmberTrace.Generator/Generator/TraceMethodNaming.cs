using System.Collections.Immutable;
using EmberTrace.Internal;

namespace EmberTrace.Generator.Generator;

internal readonly record struct ResolvedTraceMethod(TraceMethodItem Item, int Id, string Name, string? Category);

internal static class TraceMethodNaming
{
    internal static ImmutableArray<ResolvedTraceMethod> Resolve(ImmutableArray<TraceMethodItem> items)
    {
        var ordered = items
            .OrderBy(item => item.TypeKey, StringComparer.Ordinal)
            .ThenBy(item => item.SignatureKey, StringComparer.Ordinal)
            .ToImmutableArray();

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in ordered)
        {
            var key = item.TypeKey + "|" + item.MethodName;
            counts.TryGetValue(key, out var count);
            counts[key] = count + 1;
        }

        var builder = ImmutableArray.CreateBuilder<ResolvedTraceMethod>(ordered.Length);

        foreach (var item in ordered)
        {
            var name = item.ExplicitName;

            if (name is null)
            {
                name = item.TypeName + "." + item.MethodName;
                if (counts[item.TypeKey + "|" + item.MethodName] > 1)
                    name += item.DisplaySignature;
            }

            var id = item.ExplicitId != 0 ? item.ExplicitId : TraceIds.Stable(name);
            builder.Add(new ResolvedTraceMethod(item, id, name, item.Category));
        }

        // Preserve the short names of unambiguous methods for existing traces.
        var collisions = builder.Where(m => m.Item.ExplicitName is null && m.Item.ExplicitId == 0)
            .GroupBy(m => m.Name, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToImmutableHashSet(StringComparer.Ordinal);

        for (var i = 0; i < builder.Count; i++)
        {
            var resolved = builder[i];
            var item = resolved.Item;
            if (item.ExplicitName is not null || item.ExplicitId != 0 || !collisions.Contains(resolved.Name))
                continue;

            var name = item.TypeKey + "." + item.SignatureKey;
            builder[i] = resolved with { Name = name, Id = TraceIds.Stable(name) };
        }

        return builder.ToImmutable();
    }
}