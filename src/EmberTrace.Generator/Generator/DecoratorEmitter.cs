using System.Collections.Immutable;
using System.Text;

namespace EmberTrace.Generator.Generator;

internal static class DecoratorEmitter
{
    internal static string HintName(DecoratorItem item)
    {
        var sb = new StringBuilder("EmberTrace.Decorator.");

        var key = item.Namespace + "." + item.DecoratorName + item.TypeParameters;
        sb.Append(Internal.TraceIds.Stable(key).ToString("x8", System.Globalization.CultureInfo.InvariantCulture)).Append('.');
        foreach (var c in key)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');

        return sb.Append(".g.cs").ToString();
    }

    internal static string Render(DecoratorItem item, ImmutableArray<ResolvedTraceMethod> methods,
        bool emitRegistration)
    {
        var sb = new StringBuilder();

        sb.AppendLine("#nullable enable");
        sb.AppendLine();

        var indent = 0;

        if (item.Namespace.Length > 0)
        {
            sb.Append("namespace ").AppendLine(item.Namespace);
            sb.AppendLine("{");
            indent = 1;
        }

        WrapperEmitter.Indent(sb, indent)
            .Append(item.Accessibility).Append(" sealed class ")
            .Append(item.DecoratorName).Append(item.TypeParameters)
            .Append(" : ").Append(item.InterfaceType)
            .Append(item.IsDisposable ? ", global::System.IDisposable" : string.Empty)
            .Append(item.IsAsyncDisposable ? ", global::System.IAsyncDisposable" : string.Empty)
            .AppendLine(item.Constraints);
        WrapperEmitter.Indent(sb, indent).AppendLine("{");

        WrapperEmitter.Indent(sb, indent + 1)
            .Append("private readonly ").Append(item.InterfaceType).AppendLine(" _inner;");
        sb.AppendLine();
        WrapperEmitter.Indent(sb, indent + 1)
            .Append("public ").Append(item.DecoratorName)
            .Append('(').Append(item.InterfaceType).AppendLine(" inner)");
        WrapperEmitter.Indent(sb, indent + 1).AppendLine("{");
        WrapperEmitter.Indent(sb, indent + 2).AppendLine("_inner = inner;");
        WrapperEmitter.Indent(sb, indent + 1).AppendLine("}");

        foreach (var method in methods)
        {
            sb.AppendLine();
            WrapperEmitter.RenderMember(sb, indent + 1, method);
        }

        foreach (var member in item.Forwarded.Values)
        {
            sb.AppendLine();
            WrapperEmitter.Indent(sb, indent + 1).AppendLine(member);
        }

        RenderDisposal(sb, indent + 1, item);

        WrapperEmitter.Indent(sb, indent).AppendLine("}");

        if (emitRegistration)
            RenderRegistration(sb, indent, item);

        if (item.Namespace.Length > 0)
            sb.AppendLine("}");

        return sb.ToString();
    }

    private static void RenderDisposal(StringBuilder sb, int indent, DecoratorItem item)
    {
        if (item.IsDisposable)
        {
            sb.AppendLine();
            WrapperEmitter.Indent(sb, indent).AppendLine("public void Dispose()");
            WrapperEmitter.Indent(sb, indent).AppendLine("{");
            WrapperEmitter.Indent(sb, indent + 1).AppendLine("if (_inner is global::System.IDisposable disposable)");
            WrapperEmitter.Indent(sb, indent + 2).AppendLine("disposable.Dispose();");
            WrapperEmitter.Indent(sb, indent).AppendLine("}");
        }

        if (!item.IsAsyncDisposable)
            return;

        sb.AppendLine();
        WrapperEmitter.Indent(sb, indent).AppendLine("public global::System.Threading.Tasks.ValueTask DisposeAsync()");
        WrapperEmitter.Indent(sb, indent + 1)
            .AppendLine(
                "=> _inner is global::System.IAsyncDisposable disposable ? disposable.DisposeAsync() : default;");
    }

    private static void RenderRegistration(StringBuilder sb, int indent, DecoratorItem item)
    {
        sb.AppendLine();
        WrapperEmitter.Indent(sb, indent)
            .Append(item.Accessibility).Append(" static class ")
            .Append(item.DecoratorName).AppendLine("Registration");
        WrapperEmitter.Indent(sb, indent).AppendLine("{");
        WrapperEmitter.Indent(sb, indent + 1)
            .Append("public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection Add")
            .Append(item.DecoratorName).Append(item.TypeParameters)
            .AppendLine("(")
            .Append(' ', (indent + 3) * 4)
            .AppendLine("this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services,")
            .Append(' ', (indent + 3) * 4)
            .Append("global::Microsoft.Extensions.DependencyInjection.ServiceLifetime lifetime")
            .AppendLine(" = global::Microsoft.Extensions.DependencyInjection.ServiceLifetime.Scoped)")
            .Append(' ', (indent + 1) * 4)
            .AppendLine(item.Constraints.Length == 0 ? string.Empty : item.Constraints.TrimStart());
        WrapperEmitter.Indent(sb, indent + 1).AppendLine("{");
        WrapperEmitter.Indent(sb, indent + 2)
            .Append("services.Add(new global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor(")
            .Append("typeof(").Append(item.InterfaceType).AppendLine("),");
        WrapperEmitter.Indent(sb, indent + 3)
            .Append("provider => new ").Append(item.DecoratorName).Append(item.TypeParameters)
            .Append("(global::Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<")
            .Append(item.ClassName).Append(item.TypeParameters).AppendLine(">(provider)),");
        WrapperEmitter.Indent(sb, indent + 3).AppendLine("lifetime));");
        WrapperEmitter.Indent(sb, indent + 2).AppendLine("return services;");
        WrapperEmitter.Indent(sb, indent + 1).AppendLine("}");
        WrapperEmitter.Indent(sb, indent).AppendLine("}");
    }
}