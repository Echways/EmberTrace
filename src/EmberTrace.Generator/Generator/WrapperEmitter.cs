using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace EmberTrace.Generator.Generator;

internal static class WrapperEmitter
{
    private const string ScopeVariable = "__emberTraceScope";

    internal static string HintName(TraceMethodItem item)
    {
        var sb = new StringBuilder("EmberTrace.Trace.");

        sb.Append(Internal.TraceIds.Stable(item.TypeKey).ToString("x8", CultureInfo.InvariantCulture)).Append('.');
        foreach (var c in item.TypeKey)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');

        return sb.Append(".g.cs").ToString();
    }

    internal static string Render(ImmutableArray<ResolvedTraceMethod> methods)
    {
        var first = methods[0].Item;
        var sb = new StringBuilder();

        sb.AppendLine("#nullable enable");
        sb.AppendLine();

        var indent = 0;

        if (first.Namespace.Length > 0)
        {
            sb.Append("namespace ").AppendLine(first.Namespace);
            sb.AppendLine("{");
            indent = 1;
        }

        foreach (var header in first.TypeChain.Values)
        {
            Indent(sb, indent).AppendLine(header);
            Indent(sb, indent).AppendLine("{");
            indent++;
        }

        var separate = false;
        foreach (var method in methods)
        {
            if (separate)
                sb.AppendLine();

            separate = true;
            RenderMember(sb, indent, method);
        }

        for (var i = first.TypeChain.Values.Length - 1; i >= 0; i--)
        {
            indent--;
            Indent(sb, indent).AppendLine("}");
        }

        if (first.Namespace.Length > 0)
            sb.AppendLine("}");

        return sb.ToString();
    }

    internal static void RenderMember(StringBuilder sb, int indent, ResolvedTraceMethod method)
    {
        if (method.Item.IsAsync)
            RenderAsync(sb, indent, method);
        else
            RenderSync(sb, indent, method);
    }

    internal static void RenderHeader(StringBuilder sb, int indent, string modifiers, TraceMethodItem item)
    {
        Indent(sb, indent)
            .Append(modifiers).Append(' ')
            .Append(item.ReturnType).Append(' ')
            .Append(MethodSignature.Identifier(item.MethodName)).Append(item.TypeParameters)
            .Append('(').Append(Declarations(item)).Append(')')
            .AppendLine(item.Constraints);
    }

    internal static string Declarations(TraceMethodItem item)
    {
        return string.Join(", ", item.Parameters.Values.Select(p => p.Declaration));
    }

    internal static string Arguments(TraceMethodItem item)
    {
        return string.Join(", ", item.Parameters.Values.Select(p => p.Argument));
    }

    internal static string Call(TraceMethodItem item, string target)
    {
        return target + item.TypeParameters + "(" + Arguments(item) + ")";
    }

    internal static StringBuilder Indent(StringBuilder sb, int level)
    {
        return sb.Append(' ', level * 4);
    }

    private static void RenderSync(StringBuilder sb, int indent, ResolvedTraceMethod method)
    {
        var item = method.Item;

        RenderHeader(sb, indent, item.Modifiers, item);
        Indent(sb, indent).AppendLine("{");
        Indent(sb, indent + 1)
            .Append("using var ").Append(LocalName(item))
            .Append(" = global::EmberTrace.Tracer.Scope(")
            .Append(method.Id.ToString(CultureInfo.InvariantCulture)).AppendLine(");");
        Indent(sb, indent + 1)
            .Append(item.ReturnsValue ? "return " : string.Empty)
            .Append(CoreCall(item)).AppendLine(";");
        Indent(sb, indent).AppendLine("}");
    }

    private static string LocalName(TraceMethodItem item)
    {
        var name = ScopeVariable;
        while (item.Parameters.Values.Any(p => p.Name == name))
            name += "_";
        return name;
    }

    private static string CoreCall(TraceMethodItem item)
    {
        var target = item.CoreName;
        if (!item.Modifiers.Split(' ').Contains("static"))
            target = "this." + target;
        return Call(item, target);
    }

    private static void RenderAsync(StringBuilder sb, int indent, ResolvedTraceMethod method)
    {
        var item = method.Item;
        var scope = LocalName(item);
        var call = CoreCall(item);
        RenderHeader(sb, indent, item.Modifiers, item);
        Indent(sb, indent).AppendLine("{");
        Indent(sb, indent + 1).AppendLine("if (!global::EmberTrace.Tracer.IsRunning)");
        Indent(sb, indent + 2).Append("return ").Append(call).AppendLine(";");
        sb.AppendLine();
        Indent(sb, indent + 1).Append("var ").Append(scope)
            .Append(" = global::EmberTrace.Tracer.ScopeAsync(")
            .Append(method.Id.ToString(CultureInfo.InvariantCulture)).AppendLine(");");
        Indent(sb, indent + 1).AppendLine("try");
        Indent(sb, indent + 1).AppendLine("{");
        Indent(sb, indent + 2).Append("return ").Append(scope).Append(".Track(").Append(call).AppendLine(");");
        Indent(sb, indent + 1).AppendLine("}");
        Indent(sb, indent + 1).AppendLine("catch");
        Indent(sb, indent + 1).AppendLine("{");
        Indent(sb, indent + 2).Append(scope).AppendLine(".DisposeAsync().GetAwaiter().GetResult();");
        Indent(sb, indent + 2).AppendLine("throw;");
        Indent(sb, indent + 1).AppendLine("}");
        Indent(sb, indent).AppendLine("}");
    }
}