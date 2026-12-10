using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Cecilifier.ApiDriver.MonoCecil;
using Cecilifier.ApiDriver.SystemReflectionMetadata;
using Cecilifier.Core.AST;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.Naming;
using NUnit.Framework;
using NUnit.Framework.Internal;

namespace Cecilifier.Core.Tests.Tests.Unit
{
    [TestFixture]
    public class MappingTests
    {
        [Test]
        public void Test_CecilifierPreamble_LineCount()
        {
            var result = RunCecilifier("class Foo {}");
            
            Assert.That(
                result.Mappings[0].Cecilified.Begin.Line,
                Is.EqualTo(result.Context.ApiDriver.PreambleLineCount),
                $"If this test ever fail check the method {result.Context.ApiDriver.GetType().Name}.AsCecilApplication(). Most likely property `{result.Context.ApiDriver.GetType().Name}.PreambleLineCount` does not match the first line appended after the preamble.");
        }

        [Test]
        public void Test_ClassAndMethod_InSingleLine()
        {
            //                                        1         2         3         4         5
            //                               12345678901234567890123456789012345678901234567890
            var result = RunCecilifier("class Foo { int Sum(int i, int j) => i + j; }");
            var message = $"Actual Mapping:{Environment.NewLine}{result.Mappings.DumpAsString()}\n\n{result.GeneratedCode.ReadToEnd()}";
            
            Assert.That(result.Mappings.Count, Is.EqualTo(9), message);

            // Whole class
            Assert.That(result.Mappings[0].Source.Begin.Line, Is.EqualTo(1), message);
            Assert.That(result.Mappings[0].Source.Begin.Column, Is.EqualTo(1), message);
            Assert.That(result.Mappings[0].Source.End.Column, Is.EqualTo(46), message);

            Assert.That(result.Mappings[0].Cecilified.Begin.Line, Is.EqualTo(25), message);
            Assert.That(result.Mappings[0].Cecilified.End.Line, Is.EqualTo(55), message);

            // => int Sum(int i, int j) => i + j;
            Assert.That(result.Mappings[1].Source.Begin.Line, Is.EqualTo(1), message);
            Assert.That(result.Mappings[1].Source.Begin.Column, Is.EqualTo(13), message);
            Assert.That(result.Mappings[1].Source.End.Column, Is.EqualTo(44), message);

            Assert.That(result.Mappings[1].Cecilified.Begin.Line, Is.EqualTo(30), message);
            Assert.That(result.Mappings[1].Cecilified.End.Line, Is.EqualTo(47), message);
            
            // parameter i
            Assert.That(result.Mappings[2].Source.Begin.Line, Is.EqualTo(1), message);
            Assert.That(result.Mappings[2].Source.Begin.Column, Is.EqualTo(21), message);
            Assert.That(result.Mappings[2].Source.End.Column, Is.EqualTo(26), message);

            Assert.That(result.Mappings[2].Cecilified.Begin.Line, Is.EqualTo(37), message);
            Assert.That(result.Mappings[2].Cecilified.End.Line, Is.EqualTo(39), message);
            
            // parameter j
            Assert.That(result.Mappings[3].Source.Begin.Line, Is.EqualTo(1), message);
            Assert.That(result.Mappings[3].Source.Begin.Column, Is.EqualTo(28), message);
            Assert.That(result.Mappings[3].Source.End.Column, Is.EqualTo(33), message);

            Assert.That(result.Mappings[3].Cecilified.Begin.Line, Is.EqualTo(39), message);
            Assert.That(result.Mappings[3].Cecilified.End.Line, Is.EqualTo(41), message);
            
            // => i + j;
            Assert.That(result.Mappings[4].Source.Begin.Line, Is.EqualTo(1), message);
            Assert.That(result.Mappings[4].Source.Begin.Column, Is.EqualTo(35), message);

            Assert.That(result.Mappings[4].Cecilified.Begin.Line, Is.EqualTo(41), message);
            Assert.That(result.Mappings[4].Cecilified.End.Line, Is.EqualTo(46), message);
        }

        [Test]
        public void Test_Content_Matches_ReportedCecilifiedMappings()
        {
            var result = RunCecilifier("class Foo { int Sum(int i, int j) => i + j; }");
            var cecilifiedCode = result.GeneratedCode.ReadToEnd();
            var message = $"Actual Mapping:{Environment.NewLine}{result.Mappings.DumpAsString()}\n\n{cecilifiedCode}";

            var cecilifiedLines = cecilifiedCode.Split(Environment.NewLine);
            
            // Whole class
            Assert.That(cecilifiedLines[result.Mappings[0].Cecilified.Begin.Line], Contains.Substring("//Class : Foo"), message);
            
            // Method Sum()...
            Assert.That(cecilifiedLines[result.Mappings[1].Cecilified.Begin.Line], Contains.Substring("//Method : Sum"), message);
        }

        [Test]
        public void SRM_SmokingTest()
        {
            var snippet = """
                          class Foo
                          {
                              void TestLocalVariables(int j)
                              {
                          /*
                          0         1         2         3
                          0123456789012345678901234567890123456789
                          */
                                 int xyz = j + 1; // Line #9
                                 if (j > 10)
                                 {
                                     string theString = "yeah"; // Line #12
                                 }
                              }    
                          }
                          """;
            
            var result = RunCecilifier<SystemReflectionMetadataContext>(snippet);

            ReadOnlySpan<char> generatedCode = result.GeneratedCode.ReadToEnd();
            
            AssertMapping(generatedCode, result.Mappings, snippet, 9, "xyz", @"Int32\(\)");
            AssertMapping(generatedCode, result.Mappings, snippet, 12, "theString", @"String\(\)");

            static void AssertMapping(ReadOnlySpan<char> generatedCode, IList<Mapping> mappings, ReadOnlySpan<char> snippet, int line, string expected, ReadOnlySpan<char> expectedType)
            {
                var nodesAtLine = mappings.Where(m => m.Source.Begin.Line == line);
                Span<Range> ranges = stackalloc Range[128];
                
                var count = snippet.Split(ranges, '\n');
                Assert.That(count, Is.LessThan(128), "Not enough space in the stackalloced range.");
                
                foreach (var node in nodesAtLine)
                {
                    // extracts the exact string from the mapped region                    
                    var mappedSourceContent = snippet[ranges[node.Source.Begin.Line - 1]][new Range(node.Source.Begin.Column - 1, node.Source.End.Column)];
                    if (mappedSourceContent.Trim().CompareTo(expected, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        // we found the expected string... lets check the cecilified code and look for a variable being added with an specific type. 
                        int targetLine = node.Cecilified.Begin.Line;
                        count = generatedCode.Split(ranges, '\n');
                        
                        // Cecilified code is usually much longer than the snippet and probably has more than ranges.Length lines
                        // in that case `count` will be equal ranges.Length and the last range will represent the region of the 
                        // string not split.
                        while (count == ranges.Length && targetLine > count)
                        {
                            targetLine -= count;
                            
                            generatedCode = generatedCode[ranges[^1]]; // take the reminder of the string (not splited region)
                            count = generatedCode.Split(ranges, '\n'); // and split it again.
                        }
                        
                        Assert.That(generatedCode[ranges[targetLine]].ToString(), Does.Match($"""\s*l_testLocalVariables_Encoder_\d+\.AddVariable\(\).Type\(isByRef: false\).{expectedType};"""));
                        
                        return;
                    }
                }
                
                Assert.Fail($"{expected} variable name mapping not found.");
            }
        }

        private static CecilifierResult RunCecilifier<TContext>(string code) where TContext : IVisitorContext
        {
            var memoryStream = new MemoryStream();
            memoryStream.Write(System.Text.Encoding.ASCII.GetBytes(code));
            memoryStream.Position = 0;

            var options = new CecilifierOptions { References = TContext.BclAssembliesForCompilation(), Naming = new DefaultNameStrategy()};
            return  Cecilifier.Process<TContext>(memoryStream, options);
        }
        
        private static CecilifierResult RunCecilifier(string code) => RunCecilifier<MonoCecilContext>(code);
    }
}
