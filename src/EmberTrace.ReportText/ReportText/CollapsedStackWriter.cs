using System.Globalization;
using System.Text;
using EmberTrace.Analysis.Model;
using EmberTrace.Metadata;

namespace EmberTrace.ReportText;

internal static class CollapsedStackWriter
{
    public static void Write(ProcessedTrace trace, TextWriter output, ITraceMetadataProvider? meta)
    {
        var path = new StringBuilder(256);

        var pending = new Stack<(CallTreeNode Node, int PrefixLength)>();
        PushChildren(trace.GlobalRoot);
        while (pending.TryPop(out var entry))
        {
            path.Length = entry.PrefixLength;
            if (path.Length > 0)
                path.Append(';');

            meta.Resolve(entry.Node.Id, out var name, out _);
            AppendFrame(path, name);
            var microseconds = (long)Math.Round(entry.Node.ExclusiveMs * 1000.0);
            if (microseconds > 0)
            {
                output.Write(path);
                output.Write(' ');
                output.Write(microseconds.ToString(CultureInfo.InvariantCulture));
                output.Write('\n');
            }

            PushChildren(entry.Node);
        }

        void PushChildren(CallTreeNode node)
        {
            for (var i = node.Children.Count - 1; i >= 0; i--)
                pending.Push((node.Children[i], path.Length));
        }
    }

    private static void AppendFrame(StringBuilder path, string name)
    {
        foreach (var c in name)
            path.Append(c switch
            {
                ';' => ':',
                '\r' or '\n' => ' ',
                _ => c
            });
    }
}