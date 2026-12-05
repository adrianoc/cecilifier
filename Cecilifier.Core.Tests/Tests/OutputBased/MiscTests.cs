using Cecilifier.ApiDriver.MonoCecil;
using Cecilifier.ApiDriver.SystemReflectionMetadata;
using Cecilifier.Core.AST;
using Cecilifier.Core.Tests.Framework;
using NUnit.Framework;

namespace Cecilifier.Core.Tests.OutputBased;


[TestFixture(typeof(MonoCecilContext))]
[TestFixture(typeof(SystemReflectionMetadataContext))]
public class MiscTests<TContext> : OutputBasedTestBase<TContext> where TContext : IVisitorContext
{
    [Test]
    public void ForeachTest()
    {
        AssertOutput("""
                     var items = new [] { 3, 2, 1 };
                     foreach(var i in items)
                        System.Console.Write(i);
                     """, "321");
    }
    
    
    [Test]
    public void Span_Slice_Range()
    {
        AssertOutput("""
                            System.Span<int> b = [1, 2, 3, 4, 5];
                            b = b[1..3];
                            System.Console.Write($"{ b[0] + b[1] }");

                            [System.Runtime.CompilerServices.InlineArray(5)]
                            public struct Buffer { private int _element0; }
                            """, "5", "ReturnPtrToStack");
    }
}
