using System;
using Cecilifier.ApiDriver.SystemReflectionMetadata;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.Tests.Tests.Unit.Framework;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NUnit.Framework;

namespace Cecilifier.Core.Tests.Tests.Unit.ApiDriver;

[TestFixture]
internal class DelayedDefinitionsManagerTests : CecilifierContextBasedTestBase<SystemReflectionMetadataContext>
{
    [TestCase("T1V", "T2V")]
    [TestCase("T1V")]
    public void NoMethods(params string[] typeVariables)
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        var context = NewContext();
        
        foreach (var typeVariable in typeVariables)
        {
            context.DelayedDefinitionsManager.RegisterTypeDefinition(typeVariable, MemberKind.Class, testContext.OnTypeRegistration);
        }

        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        
        foreach (var typeVariable in typeVariables)
            Assert.That(testContext.Result[typeVariable].FirstMethodHandle, Is.EqualTo("MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1)"));
    }
    
    [Test]
    public void SingleTypeWithSingleMethod()
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        var context = NewContext();
        
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T1V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T1V", "M1V", (ctx, tdr) => "T1M1");
        
        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        
        Assert.That(testContext.Result["T1V"].FirstMethodHandle, Is.EqualTo("T1M1"));
    }
    
    [Test]
    public void SingleTypeWithTwoMethods()
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        
        var context = NewContext();
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T1V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T1V", "M1V", (ctx, tdr) => "T1M1");
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T1V", "M2V",(ctx, tdr) => "T1M2");
        
        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        
        Assert.That(testContext.Result["T1V"].FirstMethodHandle, Is.EqualTo("T1M1"));
    }
    
    [TestCase("T1V")]
    [TestCase("T2V")]
    public void TwoTypes_MethodOnlyInOne(string declaringTypeName)
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        var context = NewContext();
        
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T1V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T2V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterMethodDefinition(declaringTypeName, "M1V",(ctx, tdr) => "TheMethod");
        
        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        
        AssertMethodToken(declaringTypeName, "T1V");
        AssertMethodToken(declaringTypeName, "T2V");

        void AssertMethodToken(string typeWithMethodVariable, string testTypeVariable)
        {
            Assert.That(testContext.Result[testTypeVariable].FirstMethodHandle, Is.EqualTo(typeWithMethodVariable == testTypeVariable ? "TheMethod" : "MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1)"));
        }
    }        
    
    [Test]
    public void TwoTypes_MethodsInBoth()
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        var context = NewContext();
        
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T1V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T2V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T1V", "M1V", (ctx, tdr) => "T1M");
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T2V", "M2V", (ctx, tdr) => "T2M");
        
        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        
        Assert.That(testContext.Result["T1V"].FirstMethodHandle, Is.EqualTo("T1M"));
        Assert.That(testContext.Result["T2V"].FirstMethodHandle, Is.EqualTo("T2M"));
    }    
    
    [Test]
    public void TreeTypes_MethodsInLastTwo()
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        var context = NewContext();
        
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T1V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T2V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T3V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T2V", "M1V", (ctx, tdr) => "T2M");
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T3V", "M2V", (ctx, tdr) => "T3M");
        
        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        

        Assert.That(testContext.Result["T1V"].FirstMethodHandle, Is.EqualTo("MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1)"));
        Assert.That(testContext.Result["T2V"].FirstMethodHandle, Is.EqualTo("T2M"));
        Assert.That(testContext.Result["T3V"].FirstMethodHandle, Is.EqualTo("T3M"));
    }
    
    [Test]
    public void FourTypes_MethodsInSecondAndLastOnes()
    {
        var testContext = new DelayedDefinitionsManagerTestContext();
        var context = NewContext();
        
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T1V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T2V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T3V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterTypeDefinition("T4V", MemberKind.Class, testContext.OnTypeRegistration);
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T2V", "M1V", (ctx, tdr) => "T2M");
        context.DelayedDefinitionsManager.RegisterMethodDefinition("T4V", "M2V", (ctx, tdr) => "T4M");
        
        context.DelayedDefinitionsManager.ProcessDefinitions(context);
        
        Assert.That(testContext.Result["T1V"].FirstMethodHandle, Is.EqualTo("MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1)"));
        Assert.That(testContext.Result["T2V"].FirstMethodHandle, Is.EqualTo("T2M"));
        Assert.That(testContext.Result["T3V"].FirstMethodHandle, Is.EqualTo("MetadataTokens.MethodDefinitionHandle(metadata.GetRowCount(TableIndex.MethodDef) + 1)"));
        Assert.That(testContext.Result["T4V"].FirstMethodHandle, Is.EqualTo("T4M"));
    }
    
    protected override string Snippet => "class NotRelevant {}"; 
}
