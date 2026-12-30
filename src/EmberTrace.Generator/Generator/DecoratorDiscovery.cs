using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;

namespace EmberTrace.Generator.Generator;

internal readonly record struct DecoratorItem(
    string Namespace,
    string Accessibility,
    string ClassName,
    string DecoratorName,
    string InterfaceType,
    string TypeParameters,
    string Constraints,
    EquatableArray<TraceMethodItem> Methods,
    EquatableArray<string> Forwarded,
    EquatableArray<string> Untraced,
    LocationInfo? Location,
    int InterfaceCount,
    bool IsDisposable,
    bool IsAsyncDisposable,
    string? Unsupported = null);

internal static class DecoratorDiscovery
{
    private const string DisposableName = "System.IDisposable";
    private const string AsyncDisposableName = "System.IAsyncDisposable";

    internal static DecoratorItem? From(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not INamedTypeSymbol type)
            return null;

        var location = LocationInfo.From(context.TargetNode);
        var candidates = type.Interfaces.Where(static candidate => !IsDisposal(candidate)).ToImmutableArray();
        var target = Target(context, candidates);

        DecoratorItem Invalid(string? reason) => new(string.Empty, "public", type.Name, "Traced" + type.Name,
            string.Empty, string.Empty, string.Empty, default, default, default, location, candidates.Length,
            false, false, reason);

        if (target is null)
            return Invalid(null);
        if (!type.AllInterfaces.Contains(target, SymbolEqualityComparer.Default) || IsDisposal(target))
            return Invalid(target.ToDisplayString());
        if (type.ContainingType is not null)
            return Invalid("nested class");

        var methods = ImmutableArray.CreateBuilder<TraceMethodItem>();
        var forwarded = ImmutableArray.CreateBuilder<string>();
        var untraced = ImmutableArray.CreateBuilder<string>();

        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in MembersOf(target))
        {
            if (member.DeclaredAccessibility != Accessibility.Public ||
                member is IMethodSymbol { MethodKind: not MethodKind.Ordinary })
                continue;

            if (member.IsStatic && !member.IsAbstract)
                continue;
            if (member.IsStatic || !signatures.Add(MemberKey(member)) ||
                member is IPropertySymbol { SetMethod.IsInitOnly: true })
                return Invalid(member.ToDisplayString());

            switch (member)
            {
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method
                    when TraceMethodShape.HasTraceableSignature(method):
                    methods.Add(Method(type, method));
                    break;
                case IMethodSymbol { MethodKind: MethodKind.Ordinary } method:
                    forwarded.Add(ForwardMethod(method));
                    untraced.Add(method.ContainingType.Name + "." + method.Name);
                    break;
                case IPropertySymbol property:
                    forwarded.Add(ForwardProperty(property));
                    break;
                case IEventSymbol @event:
                    forwarded.Add(ForwardEvent(@event));
                    break;
            }
        }

        return new DecoratorItem(
            type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString(),
            type.DeclaredAccessibility == Accessibility.Public && target.DeclaredAccessibility == Accessibility.Public
                ? "public" : "internal",
            type.Name,
            "Traced" + type.Name,
            MethodSignature.Render(target),
            TypeParametersOf(type),
            ConstraintsOf(type),
            new EquatableArray<TraceMethodItem>(methods.ToImmutable()),
            new EquatableArray<string>(forwarded.ToImmutable()),
            new EquatableArray<string>(untraced.ToImmutable()),
            location,
            candidates.Length,
            Implements(type, DisposableName),
            Implements(type, AsyncDisposableName));
    }

    internal static ImmutableArray<Diagnostic> Diagnose(DecoratorItem item)
    {
        var builder = ImmutableArray.CreateBuilder<Diagnostic>();
        var origin = item.Location?.ToLocation();

        if (item.InterfaceType.Length == 0)
        {
            builder.Add(item.Unsupported is null
                ? Diagnostic.Create(Diagnostics.AmbiguousInterface, origin, item.ClassName, item.InterfaceCount)
                : Diagnostic.Create(Diagnostics.UnsupportedDecorator, origin, item.ClassName, item.Unsupported));
            return builder.ToImmutable();
        }

        foreach (var member in item.Untraced.Values)
            builder.Add(Diagnostic.Create(Diagnostics.UntracedMember, origin, member));

        return builder.ToImmutable();
    }

    private static INamedTypeSymbol? Target(GeneratorAttributeSyntaxContext context,
        ImmutableArray<INamedTypeSymbol> candidates)
    {
        foreach (var attribute in context.Attributes)
            foreach (var argument in attribute.NamedArguments)
                if (argument.Key == "Interface" && argument.Value.Value is INamedTypeSymbol chosen)
                    return chosen;

        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static IEnumerable<ISymbol> MembersOf(INamedTypeSymbol target)
    {
        foreach (var declaring in target.AllInterfaces.Insert(0, target))
        {
            if (IsDisposal(declaring))
                continue;

            foreach (var member in declaring.GetMembers())
                yield return member;
        }
    }

    private static string MemberKey(ISymbol member)
    {
        return member switch
        {
            IMethodSymbol method => "M:" + MethodSignature.SignatureKey(method),
            IPropertySymbol { IsIndexer: true } indexer =>
                "I:" + string.Join(",", indexer.Parameters.Select(p => MethodSignature.Render(p.Type))),
            _ => member.Kind + ":" + member.Name
        };
    }

    private static bool IsDisposal(INamedTypeSymbol type)
    {
        return type.ToDisplayString() is DisposableName or AsyncDisposableName;
    }

    private static bool Implements(INamedTypeSymbol type, string interfaceName)
    {
        return type.AllInterfaces.Any(candidate => candidate.ToDisplayString() == interfaceName);
    }

    private static TraceMethodItem Method(INamedTypeSymbol type, IMethodSymbol method)
    {
        return new TraceMethodItem(
            string.Empty,
            default,
            type.Name,
            method.Name,
            MethodSignature.SignatureKey(method),
            MethodSignature.DisplaySignature(method),
            "public",
            MethodSignature.Render(method.ReturnType),
            TraceMethodShape.ReturnKind(method),
            MethodSignature.TypeParameters(method),
            MethodSignature.Constraints(method),
            new EquatableArray<ParameterInfo>(MethodSignature.Parameters(method)),
            "_inner." + MethodSignature.Identifier(method.Name),
            null,
            0,
            Category(type),
            null);
    }

    private static string ForwardMethod(IMethodSymbol method)
    {
        var parameters = MethodSignature.Parameters(method);
        var typeParameters = MethodSignature.TypeParameters(method);

        var prefix = method.ReturnsByRef ? "ref " : method.ReturnsByRefReadonly ? "ref readonly " : string.Empty;
        var name = MethodSignature.Identifier(method.Name);
        return "public " + prefix + MethodSignature.Render(method.ReturnType) + " " + name + typeParameters
               + "(" + string.Join(", ", parameters.Select(p => p.Declaration)) + ")"
               + MethodSignature.Constraints(method)
               + " => " + (prefix.Length == 0 ? "" : "ref ") + "this._inner." + name + typeParameters
               + "(" + string.Join(", ", parameters.Select(p => p.Argument)) + ");";
    }

    private static string ForwardProperty(IPropertySymbol property)
    {
        var name = property.IsIndexer
            ? "this[" + string.Join(", ", property.Parameters.Select(p =>
                MethodSignature.Render(p.Type) + " " + MethodSignature.Identifier(p.Name))) + "]"
            : MethodSignature.Identifier(property.Name);

        var access = property.IsIndexer
            ? "this._inner[" + string.Join(", ", property.Parameters.Select(p =>
                MethodSignature.Identifier(p.Name))) + "]"
            : "_inner." + name;

        var prefix = property.ReturnsByRef ? "ref " : property.ReturnsByRefReadonly ? "ref readonly " : string.Empty;
        var accessors = new StringBuilder();

        if (property.GetMethod is not null)
            accessors.Append(" get => ").Append(prefix.Length == 0 ? "" : "ref ").Append(access).Append(';');

        if (property.SetMethod is not null)
            accessors.Append(" set => ").Append(access).Append(" = value;");

        return "public " + prefix + MethodSignature.Render(property.Type) + " " + name + " {" + accessors + " }";
    }

    private static string ForwardEvent(IEventSymbol @event)
    {
        return "public event " + MethodSignature.Render(@event.Type) + " " + MethodSignature.Identifier(@event.Name)
               + " { add => _inner." + MethodSignature.Identifier(@event.Name) + " += value;"
               + " remove => _inner." + MethodSignature.Identifier(@event.Name) + " -= value; }";
    }

    private static string TypeParametersOf(INamedTypeSymbol type)
    {
        return type.TypeParameters.Length == 0
            ? string.Empty
            : "<" + string.Join(", ", type.TypeParameters.Select(p => p.Name)) + ">";
    }

    private static string ConstraintsOf(INamedTypeSymbol type)
    {
        var sb = new StringBuilder();

        foreach (var parameter in type.TypeParameters)
            sb.Append(MethodSignature.ConstraintOf(parameter));

        return sb.ToString();
    }

    private static string? Category(INamedTypeSymbol type)
    {
        foreach (var attribute in type.GetAttributes())
            if (attribute.AttributeClass?.ToDisplayString() == SymbolDiscovery.TraceCategoryAttribute
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is string category)
                return category;

        return null;
    }
}