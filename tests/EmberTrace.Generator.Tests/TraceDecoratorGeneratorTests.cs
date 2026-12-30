using Microsoft.CodeAnalysis;

namespace EmberTrace.Generator.Tests;

[TestClass]
public class TraceDecoratorGeneratorTests
{
    [TestMethod]
    public void DistinctInheritedSlots_AreNotSilentlyMerged()
    {
        var output = GeneratorTestHost.Run("""
            using EmberTrace.Abstractions.Attributes;
            public interface IA { int Get(); }
            public interface IB { int Get(); }
            public interface IC : IA, IB { }
            [Trace] public class C : IC
            {
                int IA.Get() => 1;
                int IB.Get() => 2;
            }
            """);

        Assert.IsTrue(output.Diagnostics.Any(d => d.Id == "ETG016"));
    }

    [TestMethod]
    [DataRow(": IA, IB", "", 1)]
    [DataRow("", "", 1)]
    [DataRow(": IA, IB", "(Interface = typeof(IA))", 0)]
    public void InterfaceChoice_MustBeUnambiguous(string bases, string arguments, int expectedErrors)
    {
        var output = GeneratorTestHost.Run($$"""
                                             using EmberTrace.Abstractions.Attributes;

                                             public interface IA { void M(); }
                                             public interface IB { void N(); }

                                             [Trace{{arguments}}]
                                             public partial class S {{bases}}
                                             {
                                                 public void M() { }
                                                 public void N() { }
                                             }
                                             """);

        Assert.HasCount(expectedErrors,
            output.Diagnostics.Where(d => d.Id == "ETG014" && d.Severity == DiagnosticSeverity.Error));
        Assert.AreEqual(expectedErrors == 0,
            output.Sources.Keys.Any(key => key.StartsWith("EmberTrace.Decorator.", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void UnsupportedMember_ReportsETG015AsInfo()
    {
        var diagnostics = GeneratorTestHost.Run("""
                                                using System.Collections.Generic;
                                                using EmberTrace.Abstractions.Attributes;

                                                public interface IA { IAsyncEnumerable<int> Stream(); }

                                                [Trace]
                                                public partial class S : IA
                                                {
                                                    public IAsyncEnumerable<int> Stream() => null!;
                                                }
                                                """).Diagnostics;

        Assert.IsTrue(diagnostics.Any(d => d.Id == "ETG015" && d.Severity == DiagnosticSeverity.Info));
    }

    [TestMethod]
    public void Decorator_WrapsEveryTraceableMemberAndForwardsTheRest()
    {
        var source = GeneratorTestHost.RunAndCompile("""
                                                     using System.Threading.Tasks;
                                                     using EmberTrace.Abstractions.Attributes;

                                                     namespace Acme;

                                                     public interface IOrderService
                                                     {
                                                         int Count { get; }
                                                         int Price(int quantity);
                                                         Task<int> PlaceAsync(int quantity);
                                                     }

                                                     [Trace]
                                                     public partial class OrderService : IOrderService
                                                     {
                                                         public int Count => 1;
                                                         public int Price(int quantity) => quantity;
                                                         public Task<int> PlaceAsync(int quantity) => Task.FromResult(quantity);
                                                     }
                                                     """).Sources
            .First(pair => pair.Key.StartsWith("EmberTrace.Decorator.", StringComparison.Ordinal)).Value;

        StringAssert.Contains(source, "public sealed class TracedOrderService : global::Acme.IOrderService");
        StringAssert.Contains(source, "private readonly global::Acme.IOrderService _inner;");
        StringAssert.Contains(source, "public int Count { get => _inner.Count; }");
        StringAssert.Contains(source, "return this._inner.Price(quantity);");
        StringAssert.Contains(source,
            "return __emberTraceScope.Track(this._inner.PlaceAsync(quantity));");
    }

    [TestMethod]
    public void DecoratorScopeNames_UseTheClassName()
    {
        var provider = GeneratorTestHost.Run("""
                                             using EmberTrace.Abstractions.Attributes;

                                             namespace Acme;

                                             public interface IOrderService { void Save(); }

                                             [Trace]
                                             public partial class OrderService : IOrderService
                                             {
                                                 public void Save() { }
                                             }
                                             """).Source("EmberTrace.GeneratedTraceMetadataProvider.g.cs");

        StringAssert.Contains(provider, @"@""OrderService.Save""");
    }

    [TestMethod]
    public void GenericInterface_ProducesAGenericDecorator()
    {
        GeneratorTestHost.RunAndCompile("""
                                        using EmberTrace.Abstractions.Attributes;

                                        namespace Acme;

                                        public interface IRepository<T> where T : class
                                        {
                                            T? Find(int id);
                                        }

                                        [Trace]
                                        public partial class Repository<T> : IRepository<T> where T : class
                                        {
                                            public T? Find(int id) => null;
                                        }
                                        """);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    public void ServiceCollectionRegistration_IsEmittedWhenAnyReferenceDefinesIServiceCollection(
        int references, bool expected)
    {
        var libraries = Enumerable.Range(0, references)
            .Select(i => GeneratorTestHost.Library("Di" + i, ServiceCollectionSource))
            .ToArray();

        var source = GeneratorTestHost.Run("""
                                           using EmberTrace.Abstractions.Attributes;

                                           namespace Acme;

                                           public interface IOrderService { void Save(); }

                                           [Trace]
                                           public partial class OrderService : IOrderService
                                           {
                                               public void Save() { }
                                           }
                                           """, false, libraries).Sources
            .Single(pair => pair.Key.StartsWith("EmberTrace.Decorator.", StringComparison.Ordinal)).Value;

        Assert.AreEqual(expected, source.Contains("AddTracedOrderService("));
        Assert.AreEqual(expected, source.Contains("IServiceCollection"));
    }

    [TestMethod]
    public void InheritedInterfaceMembers_AreImplementedAndTraced()
    {
        var output = GeneratorTestHost.RunAndCompile("""
                                                     using EmberTrace.Abstractions.Attributes;

                                                     public interface IReader { int Read(); }
                                                     public interface IStore : IReader { void Write(int value); }

                                                     [Trace]
                                                     public partial class Store : IStore
                                                     {
                                                         public int Read() => 1;
                                                         public void Write(int value) { }
                                                     }
                                                     """);

        var source = output.SourceEndingWith("TracedStore.g.cs");
        StringAssert.Contains(source, "_inner.Read()");
        StringAssert.Contains(source, "_inner.Write(value)");
    }

    [TestMethod]
    public void DiamondInterfaces_EmitEachMemberOnce()
    {
        GeneratorTestHost.RunAndCompile("""
                                        using EmberTrace.Abstractions.Attributes;

                                        public interface IRoot { void Ping(); }
                                        public interface ILeft : IRoot { }
                                        public interface IRight : IRoot { }
                                        public interface IBoth : ILeft, IRight { }

                                        [Trace]
                                        public partial class Service : IBoth
                                        {
                                            public void Ping() { }
                                        }
                                        """);
    }

    [TestMethod]
    public void DisposableService_IsNotAmbiguous_AndForwardsDisposal()
    {
        var output = GeneratorTestHost.RunAndCompile("""
                                                     using System;
                                                     using System.Threading.Tasks;
                                                     using EmberTrace.Abstractions.Attributes;

                                                     public interface IPool { int Lease(); }

                                                     [Trace]
                                                     public partial class Pool : IPool, IDisposable, IAsyncDisposable
                                                     {
                                                         public int Lease() => 1;
                                                         public void Dispose() { }
                                                         public ValueTask DisposeAsync() => default;
                                                     }
                                                     """);

        Assert.IsEmpty(output.Diagnostics.Where(d => d.Id == "ETG014"));

        var source = output.SourceEndingWith("TracedPool.g.cs");
        StringAssert.Contains(source, "global::System.IDisposable, global::System.IAsyncDisposable");
        StringAssert.Contains(source, "disposable.Dispose();");
        StringAssert.Contains(source, "disposable.DisposeAsync()");
    }

    [TestMethod]
    public void InterfaceInheritingIDisposable_DoesNotTraceDispose()
    {
        var output = GeneratorTestHost.RunAndCompile("""
                                                     using System;
                                                     using EmberTrace.Abstractions.Attributes;

                                                     public interface IPool : IDisposable { int Lease(); }

                                                     [Trace]
                                                     public partial class Pool : IPool
                                                     {
                                                         public int Lease() => 1;
                                                         public void Dispose() { }
                                                     }
                                                     """);

        Assert.IsEmpty(output.Diagnostics.Where(d => d.Id == "ETG015"));
        Assert.DoesNotContain("Pool.Dispose", output.Source("EmberTrace.GeneratedTraceMetadataProvider.g.cs"));
    }

    private const string ServiceCollectionSource = """
                                                   namespace Microsoft.Extensions.DependencyInjection
                                                   {
                                                       public interface IServiceCollection { }
                                                   }
                                                   """;
}