namespace EmberTrace.Generator.Tests;

[TestClass]
public class TraceMethodGeneratorTests
{
    [TestMethod]
    public void ParameterNames_CannotRedirectTheCallOrHideTheScope()
    {
        GeneratorTestHost.RunAndCompile("""
            using EmberTrace.Abstractions.Attributes;

            public partial class C
            {
                [Trace] public partial int M(int MCore, int __emberTraceScope);
                private int MCore(int x, int y) => x + y;
                [Trace] public static partial int F(int FCore);
                private static int FCore(int x) => x;
            }
            """);
    }

    [TestMethod]
    public void VoidMethod_IsWrappedInASynchronousScope()
    {
        var source = Wrapper("""
                             using EmberTrace.Abstractions.Attributes;

                             namespace Acme.Orders;

                             public partial class OrderService
                             {
                                 [Trace]
                                 public partial void Save();

                                 private void SaveCore() { }
                             }
                             """);

        StringAssert.Contains(source, "namespace Acme.Orders");
        StringAssert.Contains(source, "partial class OrderService");
        StringAssert.Contains(source, "public partial void Save()");
        StringAssert.Contains(source, "using var __emberTraceScope = global::EmberTrace.Tracer.Scope(");
        StringAssert.Contains(source, "SaveCore();");
        Assert.DoesNotContain("return this.SaveCore", source);
    }

    [TestMethod]
    public void ValueReturningMethod_ReturnsTheCoreResult()
    {
        var source = Wrapper("""
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial int Sum(int a, int b);

                                 private int SumCore(int a, int b) => a + b;
                             }
                             """);

        StringAssert.Contains(source, "public partial int Sum(int a, int b)");
        StringAssert.Contains(source, "return this.SumCore(a, b);");
    }

    [TestMethod]
    public void GenericMethod_KeepsTypeParametersAndConstraints()
    {
        var source = Wrapper("""
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial T Pick<T>(T value) where T : class, new();

                                 private T PickCore<T>(T value) where T : class, new() => value;
                             }
                             """);

        StringAssert.Contains(source, "public partial T Pick<T>(T value) where T : class, new()");
        StringAssert.Contains(source, "return this.PickCore<T>(value);");
    }

    [TestMethod]
    public void NestedTypes_AreReopenedOutermostFirst()
    {
        var source = Wrapper("""
                             using EmberTrace.Abstractions.Attributes;

                             public partial class Outer
                             {
                                 public partial class Inner
                                 {
                                     [Trace]
                                     public partial void M();

                                     private void MCore() { }
                                 }
                             }
                             """);

        var outer = source.IndexOf("partial class Outer", StringComparison.Ordinal);
        var inner = source.IndexOf("partial class Inner", StringComparison.Ordinal);

        Assert.IsGreaterThanOrEqualTo(0, outer);
        Assert.IsGreaterThan(outer, inner);
    }

    [TestMethod]
    public void DefaultParameterValues_AreNotRepeated()
    {
        var source = Wrapper("""
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial void M(int a = 5);

                                 private void MCore(int a = 5) { }
                             }
                             """);

        StringAssert.Contains(source, "public partial void M(int a)");
        Assert.DoesNotContain("int a = 5", source);
    }

    [TestMethod]
    public void GlobalNamespace_EmitsNoNamespaceBlock()
    {
        var source = Wrapper("""
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial void M();

                                 private void MCore() { }
                             }
                             """);

        Assert.DoesNotContain("namespace ", source);
    }

    [TestMethod]
    public void TaskMethod_TracksTheOriginalTaskWithoutAwaitingIt()
    {
        var source = Wrapper("""
                             using System.Threading.Tasks;
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial Task<int> GetAsync(int id);

                                 private async Task<int> GetAsyncCore(int id) { await Task.Yield(); return id; }
                             }
                             """);

        StringAssert.Contains(source, "if (!global::EmberTrace.Tracer.IsRunning)");
        StringAssert.Contains(source, "return this.GetAsyncCore(id);");
        StringAssert.Contains(source, "return __emberTraceScope.Track(this.GetAsyncCore(id));");
        Assert.DoesNotContain("return await", source);
    }

    [TestMethod]
    public void NonGenericValueTask_TracksTheOriginalOperation()
    {
        var source = Wrapper("""
                             using System.Threading.Tasks;
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial ValueTask SaveAsync();

                                 private ValueTask SaveCoreAsync() => default;
                                 private ValueTask SaveAsyncCore() => default;
                             }
                             """);

        StringAssert.Contains(source, "return __emberTraceScope.Track(this.SaveAsyncCore());");
    }

    [TestMethod]
    public void StaticAsyncMethod_CallsStaticCore()
    {
        var source = Wrapper("""
                             using System.Threading.Tasks;
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public static partial Task M();

                                 private static Task MCore() => Task.CompletedTask;
                             }
                             """);

        StringAssert.Contains(source, "return __emberTraceScope.Track(MCore());");
    }

    [TestMethod]
    public void GenericAsyncMethod_PassesTypeArgumentsToTheCore()
    {
        var source = Wrapper("""
                             using System.Threading.Tasks;
                             using EmberTrace.Abstractions.Attributes;

                             public partial class C
                             {
                                 [Trace]
                                 public partial Task<T> EchoAsync<T>(T value) where T : notnull;

                                 private Task<T> EchoAsyncCore<T>(T value) where T : notnull => Task.FromResult(value);
                             }
                             """);

        StringAssert.Contains(source, "return __emberTraceScope.Track(this.EchoAsyncCore<T>(value));");
    }

    [TestMethod]
    public void TracedMethod_JoinsTheMetadataProvider()
    {
        var result = GeneratorTestHost.Run("""
                                           using EmberTrace.Abstractions.Attributes;

                                           namespace Acme;

                                           [TraceCategory("Orders")]
                                           public partial class OrderService
                                           {
                                               [Trace]
                                               public partial void Save();

                                               private void SaveCore() { }
                                           }
                                           """);

        var provider = result.Source("EmberTrace.GeneratedTraceMetadataProvider.g.cs");

        StringAssert.Contains(provider, @"@""OrderService.Save""");
        StringAssert.Contains(provider, @"@""Orders""");
    }

    [TestMethod]
    public void DifferentNamesOnOneId_StillReportETG001()
    {
        var result = GeneratorTestHost.Run("""
                                           using EmberTrace.Abstractions.Attributes;
                                           [assembly: TraceId(7, "Dup")]

                                           public partial class C
                                           {
                                               [Trace(Id = 7)]
                                               public partial void Dup();

                                               private void DupCore() { }
                                           }
                                           """);

        Assert.HasCount(1, result.Diagnostics.Where(d => d.Id == "ETG001"));
    }

    internal static string Wrapper(string code)
    {
        var sources = GeneratorTestHost.Run(code).Sources
            .Where(pair => pair.Key.StartsWith("EmberTrace.Trace.", StringComparison.Ordinal))
            .ToList();

        Assert.HasCount(1, sources);
        return sources[0].Value;
    }
}