using System.Collections.Immutable;
using System.Composition;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace EmberTrace.RoslynAnalyzers;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(TraceCandidateCodeFixProvider))]
[Shared]
public sealed class TraceCandidateCodeFixProvider : CodeFixProvider
{
    private const string TraceCandidateId = "ETA004";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(TraceCandidateId);

    public override FixAllProvider GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        if (!context.Diagnostics[0].Properties.TryGetValue("TraceId", out var traceId)
            || !int.TryParse(traceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            || root.FindNode(context.Diagnostics[0].Location.SourceSpan, getInnermostNodeForTie: true)
                .FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Body.Statements.Count: > 0 } method)
            return;

        context.RegisterCodeFix(
            CodeAction.Create(
                "Instrument with [Trace]",
                token => Apply(context.Document, root, method, id),
                nameof(TraceCandidateCodeFixProvider)),
            context.Diagnostics[0]);
    }

    private static Task<Document> Apply(
        Document document, SyntaxNode root, MethodDeclarationSyntax method, int id)
    {
        return Task.FromResult(document.WithSyntaxRoot(
            root.ReplaceNode(method, new SyntaxNode[] { Declaration(method, id), Core(method) })));
    }

    private static MethodDeclarationSyntax Declaration(MethodDeclarationSyntax method, int id)
    {
        var modifiers = method.Modifiers.Where(static modifier => !modifier.IsKind(SyntaxKind.AsyncKeyword)).ToList();

        if (!modifiers.Any(static modifier => IsAccessibility(modifier.Kind())))
            modifiers.Insert(0, SyntaxFactory.Token(SyntaxKind.PrivateKeyword));

        modifiers.Add(SyntaxFactory.Token(SyntaxKind.PartialKeyword));

        var trace = SyntaxFactory.Attribute(
            SyntaxFactory.ParseName("global::EmberTrace.Abstractions.Attributes.TraceAttribute"),
            SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.AttributeArgument(SyntaxFactory.ParseExpression(id.ToString(CultureInfo.InvariantCulture)))
                    .WithNameEquals(SyntaxFactory.NameEquals(SyntaxFactory.IdentifierName("Id"))))));

        return method
            .WithModifiers(SyntaxFactory.TokenList(modifiers))
            .WithBody(null)
            .WithExpressionBody(null)
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken))
            .AddAttributeLists(SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(trace)))
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    private static MethodDeclarationSyntax Core(MethodDeclarationSyntax method)
    {
        var kinds = method.Modifiers
            .Select(static modifier => modifier.Kind())
            .Where(static kind =>
                kind is SyntaxKind.StaticKeyword or SyntaxKind.AsyncKeyword or SyntaxKind.ReadOnlyKeyword)
            .Prepend(SyntaxKind.PrivateKeyword);

        return method
            .WithIdentifier(SyntaxFactory.Identifier(method.Identifier.ValueText + "Core"))
            .WithModifiers(SyntaxFactory.TokenList(kinds.Select(static kind => SyntaxFactory.Token(kind))))
            .WithBody(method.Body!.WithStatements(SyntaxFactory.List(method.Body.Statements.Skip(1))))
            .WithAttributeLists(default)
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    private static bool IsAccessibility(SyntaxKind kind)
    {
        return kind is SyntaxKind.PublicKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword
            or SyntaxKind.InternalKeyword;
    }
}