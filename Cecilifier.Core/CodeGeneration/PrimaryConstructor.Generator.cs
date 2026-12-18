using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Cecilifier.Core.ApiDriver;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Cecilifier.Core.AST;
using Cecilifier.Core.CodeGeneration.Extensions;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.Misc;
using Cecilifier.Core.Naming;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;

namespace Cecilifier.Core.CodeGeneration;

/// <summary>
/// Only primary constructors on *record*s are supported.
/// </summary>
public class PrimaryConstructorGenerator
{
    internal static void AddPropertiesFrom(IVisitorContext context, TypeDeclarationSyntax type, INamedTypeSymbol declaringType)
    {
        if (type.ParameterList is not null)
        {
            foreach (var parameter in type.GetUniqueParameters(context))
            {
                AddPropertyFor(context, parameter, declaringType);
                context.WriteNewLine();
            }
        }
    }

    private static void AddPropertyFor(IVisitorContext context, ParameterSyntax parameter, INamedTypeSymbol declaringType)
    {
        using var _ = LineInformationTracker.Track(context, parameter);

        var declaringTypeVariable = context.DefinitionVariables.GetLastOf(VariableMemberKind.Type);
        if (!declaringTypeVariable.IsValid)
            throw new InvalidOperationException();
        
        context.WriteComment($"Property: {parameter.Identifier.Text} (primary constructor)");
        var propDefVar = context.Naming.SyntheticVariable(parameter.Identifier.Text, ElementKind.Property);
        var paramSymbol = context.SemanticModel.GetDeclaredSymbol(parameter).EnsureNotNull<ISymbol, IParameterSymbol>();
        BodiedMemberDefinitionContext definitionContext = new (parameter.Identifier.Text, propDefVar, declaringTypeVariable.VariableName, MemberOptions.None, IlContext.None);
        var exps = context.ApiDefinitionsFactory.Property(context, definitionContext, declaringTypeVariable.MemberName, [], context.TypeResolver.Resolve(paramSymbol.Type, ResolveTargetKind.Property));
        
        context.Generate(exps);
        context.WriteNewLine();

        var publicPropertyMethodAttributes = "MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName";
        var propertyType = context.SemanticModel.GetDeclaredSymbol(parameter)!.GetMemberType();
        var propertyData = new PropertyGenerationData(
                                    declaringType.OriginalDefinition.ToDisplayString(),
                                    declaringTypeVariable.VariableName,
                                    declaringType,
                                    propDefVar,
                                    parameter.Identifier.Text,
                                    new Dictionary<string, string>
                                    {
                                        ["get"] = publicPropertyMethodAttributes,
                                        ["set"] = publicPropertyMethodAttributes
                                    },
                                    false,
                                    resolveTargetKind => context.TypeResolver.Resolve(propertyType, resolveTargetKind),
                                    propertyType.ToDisplayString(),
                                    [],
                                    "FieldAttributes.Private",
                                    OpCodes.Stfld,
                                    OpCodes.Ldfld);
        
        PropertyGenerator propertyGenerator = new (context);
        
        AddGetter();
        AddInit();

        void AddGetter()
        {
            context.WriteComment($"{propertyData.Name} getter");
            var getMethodVar = context.Naming.SyntheticVariable($"get{propertyData.Name}", ElementKind.Method);
            
            using var trackedLine = LineInformationTracker.Track(context, parameter);
            trackedLine.AssociatedWith(getMethodVar);
            
            // properties for primary ctor parameters cannot override base properties, so hasCovariantReturn = false and overridenMethod = null (none)
            var ilVar = context.ApiDriver.NewIlContext(context, $"get{propertyData.Name}", getMethodVar);
            using (propertyGenerator.AddGetterMethodDeclaration(in propertyData, getMethodVar, false, null, ilVar))
            {
                propertyGenerator.AddAutoGetterMethodImplementation(in propertyData, ilVar, getMethodVar);
            }
            context.WriteNewLine();
        }

        void AddInit()
        {
            context.WriteComment($"{propertyData.Name} init");
            var setMethodVar = context.Naming.SyntheticVariable($"set{propertyData.Name}", ElementKind.Method);
            using var trackedLine = LineInformationTracker.Track(context, parameter);
            trackedLine.AssociatedWith(setMethodVar);
            
            var ilContext = context.ApiDriver.NewIlContext(context, $"set{propertyData.Name}", setMethodVar);
            using (propertyGenerator.AddSetterMethodDeclaration(in propertyData, setMethodVar, true, $"set_{propertyData.Name}", null, ilContext))
            {
                propertyGenerator.AddAutoSetterMethodImplementation(in propertyData, ilContext);
                context.ApiDriver.WriteCilInstruction(context, ilContext, OpCodes.Ret);
            }
            context.WriteNewLine();
        }
    }

    internal static void AddPrimaryConstructor(IVisitorContext context, string recordTypeDefinitionVariable, TypeDeclarationSyntax typeDeclaration)
    {
        context.WriteComment($"Constructor: {typeDeclaration.Identifier.ValueText}{typeDeclaration.ParameterList}");
        var typeSymbol = context.SemanticModel.GetDeclaredSymbol(typeDeclaration).EnsureNotNull<ISymbol, INamedTypeSymbol>();
        
        var ctorVar = context.Naming.Constructor(typeDeclaration, false);
        string typeName = typeSymbol.OriginalDefinition.ToDisplayString();
        var parameters = typeDeclaration.ParameterList?.Parameters.Select(p => p.ToParameterSpec(context, ctorVar)).ToArray() ?? [];
        var ilContext = context.ApiDriver.NewIlContext(context, $"ctor_{typeDeclaration.Identifier.ValueText}", ctorVar);
        context.ApiDefinitionsFactory.Constructor(
                                            context,
                                            new BodiedMemberDefinitionContext(new MemberDefinitionContext(MemberKind.Constructor, "ctor", ctorVar, recordTypeDefinitionVariable) { ContainingTypeName = typeSymbol.Name }, MemberOptions.None, ilContext),
                                            typeName,
                                            false,
                                            "MethodAttributes.Public",
                                            parameters);
        
        // parameterless primary constructors still have a body comprised of a single return.
        // in this scenario Parameters will be an empty list.
        if (typeDeclaration.ParameterList?.Parameters == null)
            return;
        
        var ctorExps = context.ApiDefinitionsFactory.MethodBody(context, $"ctor_{typeDeclaration.Identifier.ValueText}", ilContext, [], []);
        context.Generate(ctorExps);

        var resolvedType = context.TypeResolver.Resolve(typeSymbol, ResolveTargetKind.TypeReference);
        var instantiatedType = context.TypeResolver.MakeGenericInstanceType("", resolvedType, [], ResolveTargetKind.GenericTypeArgument);

        var uniqueParameters = typeDeclaration.GetUniqueParameters(context).ToHashSet();
        foreach (var parameter in typeDeclaration.ParameterList.Parameters)
        {
            if (!uniqueParameters.Contains(parameter))
                continue;
            
            var paramVar = context.DefinitionVariables.GetVariable(parameter.Identifier.ValueText, VariableMemberKind.Parameter, "ctor");
            paramVar.ThrowIfVariableIsNotValid();
            
            context.ApiDriver.WriteCilInstruction(context, ilContext, OpCodes.Ldarg_0);
            context.ApiDriver.WriteCilInstruction(context, ilContext, OpCodes.Ldarg, paramVar.VariableName.AsToken());

            var backingFieldVar = context.DefinitionVariables.GetVariable(Utils.BackingFieldNameForAutoProperty(parameter.Identifier.ValueText), VariableMemberKind.Field, typeSymbol.OriginalDefinition.ToDisplayString());
            if (!backingFieldVar.IsValid)
                throw new InvalidOperationException($"Backing field variable for property '{parameter.Identifier.ValueText}' could not be found.");

            var parameterSymbol = context.SemanticModel.GetDeclaredSymbol(parameter).EnsureNotNull();
            var resolvedBakingField = typeDeclaration.TypeParameterList?.Parameters.Count > 0
                ? context.MemberResolver.ResolveField(backingFieldVar.MemberName, instantiatedType, context.TypeResolver.Resolve(parameterSymbol.Type, parameterSymbol.ToTypeResolutionContext(ResolveTargetKind.Field)))
                : backingFieldVar;
            
            context.ApiDriver.WriteCilInstruction(context, ilContext, OpCodes.Stfld, resolvedBakingField.AsToken());
        }

        if (!typeSymbol.IsValueType)
            InvokeBaseConstructor(context, ilContext, typeDeclaration);
        context.ApiDriver.WriteCilInstruction(context, ilContext, OpCodes.Ret);

        static void InvokeBaseConstructor(IVisitorContext context, IlContext ctorIlVar, TypeDeclarationSyntax typeDeclaration)
        {
            string baseCtor;
            context.ApiDriver.WriteCilInstruction(context, ctorIlVar, OpCodes.Ldarg_0);
        
            var primaryConstructorBase = typeDeclaration.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().SingleOrDefault();
            if (primaryConstructorBase != null)
            {
                // resolve base constructor and load arguments to pass to base primary constructor
                baseCtor = context.SemanticModel.GetSymbolInfo(primaryConstructorBase).Symbol.EnsureNotNull<ISymbol, IMethodSymbol>().MethodResolverExpression(context);
                foreach (var argument in primaryConstructorBase.ArgumentList.Arguments)
                {
                    ExpressionVisitor.Visit(context, ctorIlVar, argument);
                }
            }
            else
            {
                baseCtor = context.RoslynTypeSystem.SystemObject.GetMembers().OfType<IMethodSymbol>().Single(m => m is { Name: ".ctor" }).MethodResolverExpression(context);
            }
        
            context.ApiDriver.WriteCilInstruction(context, ctorIlVar, OpCodes.Call, baseCtor.AsToken());
        }
    }
}
