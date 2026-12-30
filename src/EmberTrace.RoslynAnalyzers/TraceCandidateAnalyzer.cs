using System.Collections.Immutable;
using System.Globalization;
using EmberTrace.Generator.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace EmberTrace.RoslynAnalyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TraceCandidateAnalyzer : DiagnosticAnalyzer
{
    public const string TraceCandidateId = "ETA004";

    private const string CoreSuffix = "Core";

    private static readonly DiagnosticDescriptor TraceCandidate = new(
        TraceCandidateId,
        "Method can be instrumented with Trace",
        "'{0}' opens with a manual scope and can become a [Trace] partial method",
        "EmberTrace.Usage",
        DiagnosticSeverity.Info,
        true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(TraceCandidate);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startContext =>
        {
            var tracerType = startContext.Compilation.GetTypeByMetadataName("EmberTrace.Tracer");
            if (tracerType is null)
                return;

            startContext.RegisterSyntaxNodeAction(ctx => Analyze(ctx, tracerType), SyntaxKind.MethodDeclaration);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, INamedTypeSymbol tracerType)
    {
        var method = (MethodDeclarationSyntax)context.Node;

        if (method.Modifiers.Any(SyntaxKind.PartialKeyword)
            || method.Body is not { Statements.Count: > 0 } body
            || ((CSharpParseOptions)method.SyntaxTree.Options).LanguageVersion < LanguageVersion.CSharp9
            || method.ContainsDirectives)
            return;

        if (context.SemanticModel.GetDeclaredSymbol(method, context.CancellationToken) is not { } symbol
            || !CanSplitMethod(method, symbol)
            || !TraceMethodShape.CanWrap(symbol, method)
            || IsCoreOfATracedPartial(symbol)
            || symbol.ContainingType.Name == symbol.Name + CoreSuffix
            || !symbol.ContainingType.GetMembers(symbol.Name + CoreSuffix).IsEmpty
            || !TryGetScopeId(context, body, tracerType, out var id))
            return;

        var properties = ImmutableDictionary<string, string?>.Empty
            .Add("TraceId", id.ToString(CultureInfo.InvariantCulture));
        context.ReportDiagnostic(Diagnostic.Create(TraceCandidate, method.Identifier.GetLocation(),
            properties, method.Identifier.Text));
    }

    private static bool CanSplitMethod(MethodDeclarationSyntax method, IMethodSymbol symbol)
    {
        if (method.Parent is not TypeDeclarationSyntax type
            || type is not (ClassDeclarationSyntax or StructDeclarationSyntax)
            || !type.Modifiers.Any(SyntaxKind.PartialKeyword)
            || type.Modifiers.Any(SyntaxKind.FileKeyword)
            || symbol.ContainingType.ContainingType is not null
            || symbol.ContainingType.Arity != 0
            || symbol.ContainingType.IsRefLikeType
            || symbol.MethodKind != MethodKind.Ordinary
            || symbol.Arity != 0
            || symbol.IsExtensionMethod
            || symbol.ReturnsByRef || symbol.ReturnsByRefReadonly
            || (symbol.IsAsync && symbol.ReturnsVoid)
            || method.Modifiers.Any(static modifier => modifier.Kind() is not (
                SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword
                or SyntaxKind.ProtectedKeyword or SyntaxKind.InternalKeyword
                or SyntaxKind.StaticKeyword or SyntaxKind.AsyncKeyword or SyntaxKind.ReadOnlyKeyword)))
            return false;

        return !method.Body!.DescendantNodes(static node =>
                node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
            .Any(static node => node is YieldStatementSyntax)
            && !symbol.GetAttributes().Any(static attribute =>
                attribute.AttributeClass?.ToDisplayString() == "EmberTrace.Abstractions.Attributes.TraceAttribute");
    }

    private static bool TryGetScopeId(SyntaxNodeAnalysisContext context, BlockSyntax body,
        INamedTypeSymbol tracerType, out int id)
    {
        id = default;
        var model = context.SemanticModel;
        var token = context.CancellationToken;
        if (body.Statements[0] is not LocalDeclarationStatementSyntax declaration
            || !declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword)
            || declaration.Declaration.Variables.Count != 1
            || declaration.Declaration.Variables[0] is not { Initializer.Value: InvocationExpressionSyntax invocation } variable
            || invocation.ArgumentList.Arguments.Count != 1
            || model.GetOperation(invocation, token) is not IInvocationOperation operation
            || operation.TargetMethod is not { IsStatic: true, Name: "Scope" or "ScopeAsync" }
            || !SymbolEqualityComparer.Default.Equals(operation.TargetMethod.ContainingType, tracerType)
            || operation.Arguments.FirstOrDefault(static argument => argument.ArgumentKind == ArgumentKind.Explicit)
                is not
                {
                    Parameter.Type.SpecialType: SpecialType.System_Int32,
                    Value.ConstantValue: { HasValue: true, Value: int constantId }
                }
            || model.GetDeclaredSymbol(variable, token) is not ILocalSymbol local)
            return false;

        foreach (var identifier in body.DescendantNodes().OfType<IdentifierNameSyntax>())
            if (identifier.Identifier.ValueText == local.Name && SymbolEqualityComparer.Default.Equals(
                    model.GetSymbolInfo(identifier, token).Symbol, local))
                return false;

        // Zero asks the generator to synthesize an id.
        if (constantId == 0)
            return false;

        id = constantId;
        return true;
    }

    private static bool IsCoreOfATracedPartial(IMethodSymbol method)
    {
        var name = method.Name;
        if (!name.EndsWith(CoreSuffix, StringComparison.Ordinal))
            return false;

        foreach (var member in method.ContainingType.GetMembers(name.Substring(0, name.Length - CoreSuffix.Length)))
            if (member is IMethodSymbol { IsPartialDefinition: true })
                return true;

        return false;
    }
}