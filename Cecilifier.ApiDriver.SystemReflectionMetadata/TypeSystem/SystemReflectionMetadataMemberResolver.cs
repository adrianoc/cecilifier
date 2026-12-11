using System.Runtime.CompilerServices;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.Misc;
using Cecilifier.Core.Naming;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;
using Microsoft.CodeAnalysis;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata.TypeSystem;

public class SystemReflectionMetadataMemberResolver(SystemReflectionMetadataContext context) : IMemberResolver
{
    public string ResolveMethod(IMethodSymbol method)
    {
        var methodRefVar = context.Naming.SyntheticVariable($"{method.ToValidVariableName()}", ElementKind.MemberReference);
        var toBeFound = method.AsRawMethodDefinitionVariable(VariableMemberKind.MethodReference);
        var found = context.DefinitionVariables.GetMethodVariable(toBeFound);
        if (found.IsValid)
        {
            methodRefVar = found.VariableName;
        }
        else
        {
            var methodSignatureVar = TypeSystemHelpers.NewMethodSignature(context, method);
            var containingTypeRefVar = context.TypeResolver.Resolve(method.ContainingType, ResolveTargetKind.TypeReference);
            context.Generate($$"""
                               var {{methodRefVar}} = metadata.AddMemberReference(
                                                                   {{containingTypeRefVar}},
                                                                   metadata.GetOrAddString("{{method.MappedName()}}"),
                                                                   {{methodSignatureVar.VariableName}});
                               """);

            context.WriteNewLine();
            context.DefinitionVariables.RegisterMethod(toBeFound.WithVariableName(methodRefVar));
            context.WriteComment($"[{methodRefVar}] {method}");
            context.WriteNewLine();
        }

        if (method.IsGenericMethod && (!method.IsDefinition || method.IsDefinedInCurrentAssembly(context)))
        {
            var tbf = method.AsRawMethodDefinitionVariable(VariableMemberKind.MethodInstantiation);
            var instantiationVar = TypeSystemHelpers.FindOrRegisterVariable(context, method, tbf, context.Naming.GenericInstance(method), methodRefVar, static (ctx, method, methodSpecificationVar, openMethodVar) =>
            {
                ctx.Generate($$"""
                                   MethodSpecificationHandle {{methodSpecificationVar}}; 
                                   {
                                       var tempMethodSignature = new BlobEncoder(new BlobBuilder()).MethodSpecificationSignature({{method.TypeArguments.Length}});
                                       {{
                                           string.Join('\n', method.TypeArguments.Select(typeArgument => $"tempMethodSignature.AddArgument().{ctx.TypeResolver.Resolve(typeArgument, ResolveTargetKind.GenericTypeArgument.ToTypeResolutionContext())}; // {typeArgument.Name}"))
                                       }}
                                       {{methodSpecificationVar}} = metadata.AddMethodSpecification({{openMethodVar}}, metadata.GetOrAddBlob(tempMethodSignature.Builder));
                                   }
                                   """);
                ctx.WriteNewLine();
            });
            
            methodRefVar = instantiationVar.VariableName;
        }
        return methodRefVar;
    }

    public string ResolveMethod(string declaringTypeName, string declaringTypeVariable, string methodName, ResolvedType returnType, IReadOnlyList<ParameterSpec> parameters, IReadOnlyList<string> typeParameters, MemberOptions options)
    {
        var methodReferenceToFind = new MethodDefinitionVariable(
                                                VariableMemberKind.MethodReference,
                                                declaringTypeName,
                                                methodName,
                                                parameters.Select(p => p.ElementType.Expression).ToArray(),
                                                typeParameters.ToArray());

        var found = LookupRegisteredMethod(declaringTypeName, methodName, parameters, typeParameters);
        if (found.IsValid)
            return found.VariableName;

        var safeMethodName = methodName.ToValidIdentifier();
        var methodSignatureBlobVar = context.Naming.SyntheticVariable($"{safeMethodName}_blobBuilder", ElementKind.MemberReference);
        var methodSignatureVar = context.Naming.SyntheticVariable($"{safeMethodName}_Signature", ElementKind.MemberReference);
        var methodRefVar = context.Naming.SyntheticVariable($"{safeMethodName}", ElementKind.MemberReference);

        context.DefinitionVariables.RegisterMethod(new MethodDefinitionVariable(
                                                            VariableMemberKind.MethodSignature,
                                                            declaringTypeName,
                                                            methodName,
                                                            parameters.Select(p => p.ElementType.Expression).ToArray(),
                                                            typeParameters.ToArray(),
                                                            methodSignatureVar));
        var requiredModifierOrEmpty = string.Empty;
        if ((options & MemberOptions.InitOnly) != 0)
        {
            var modifierVariable = context.TypedTypeResolver.Resolve(context.RoslynTypeSystem.ForType(typeof(IsExternalInit).FullName), ResolveTargetKind.TypeReference);
            requiredModifierOrEmpty = $"returnTypeEncoder.CustomModifiers().AddModifier({modifierVariable}, isOptional: false);\n";
        }

        context.Generate($$"""
                            var {{methodSignatureBlobVar}} = new BlobBuilder();{{Utils.GetCallLine(out var blockFirstLine)}}

                            new BlobEncoder({{methodSignatureBlobVar}}).
                                MethodSignature(isInstanceMethod: {{(options != MemberOptions.Static).ToKeyword()}}, genericParameterCount: {{typeParameters.Count}}).
                                Parameters({{parameters.Count}},
                                    returnTypeEncoder => 
                                    {
                                        {{requiredModifierOrEmpty}}returnTypeEncoder.{{returnType}};
                                    },
                                    parameters => 
                                    {
                                        {{ string.Join('\n', parameters.Select(p => ParameterExpressionFor(context, p, blockFirstLine--))) }}
                                    });

                            var {{methodSignatureVar}} = metadata.GetOrAddBlob({{methodSignatureBlobVar}});
                            var {{methodRefVar}} = metadata.AddMemberReference(
                                                                {{declaringTypeVariable}},
                                                                metadata.GetOrAddString("{{methodName}}"),
                                                                {{methodSignatureVar}});
                            """);
         
          context.WriteNewLine();
          context.DefinitionVariables.RegisterMethod(methodReferenceToFind.WithVariableName(methodRefVar));

          return methodRefVar;
    }

    public string ResolveDefaultConstructor(ITypeSymbol baseType, string _/*derivedTypeVar*/)
    {
        var parameterlessCtor = baseType.GetMembers(".ctor").OfType<IMethodSymbol>().Single(m => m.Parameters.Length == 0);
        return ResolveMethod(parameterlessCtor);
    }

    public string ResolveField(IFieldSymbol field)
    {
        var parentName = field.ContainingType.IsGenericType ? $"{field.ContainingType.ToDisplayString()}-{field.ContainingType.TypeArguments[0].Name}" : field.ContainingType.ToDisplayString();
        var found = context.DefinitionVariables.GetVariable(field.Name, VariableMemberKind.Field, parentName);
        if (found.IsValid)
            return found.VariableName;

        var resolvedDeclaringType = context.TypeResolver.Resolve(field.ContainingType, new TypeResolutionContext(ResolveTargetKind.TypeReference, TypeResolutionOptions.None));

        var fieldSignatureVarName = context.Naming.SyntheticVariable($"{field.ToValidVariableName()}_Signature", ElementKind.MemberReference);
        var fieldRefVarName = context.Naming.SyntheticVariable(field.Name, ElementKind.Field);
        var typeResolver = (SystemReflectionMetadataTypeResolver) context.TypeResolver;
        context.Generate($"""
                          BlobBuilder {fieldSignatureVarName} = new();
                          new BlobEncoder({fieldSignatureVarName}).Field().{typeResolver.Resolve(field.OriginalDefinition.Type, new TypeResolutionContext(ResolveTargetKind.Field, field.RefKind != RefKind.None ? TypeResolutionOptions.IsByRef : TypeResolutionOptions.None))};
                          var {fieldRefVarName} = metadata.AddMemberReference({resolvedDeclaringType}, metadata.GetOrAddString("{field.Name}"), metadata.GetOrAddBlob({fieldSignatureVarName}));
                          """);

        context.WriteNewLine();

        context.DefinitionVariables.RegisterNonMethod(parentName, field.Name, VariableMemberKind.Field, fieldRefVarName);

        return fieldRefVarName;
    }
    
    public string ResolveField(string fieldName, ResolvedType declaringType, ResolvedType fieldType)
    {
        var fieldNameAsValidIdentifier = fieldName.ToValidIdentifier();
        var found = context.DefinitionVariables.GetVariable(fieldName, VariableMemberKind.Field, declaringType.Expression);
        if (found.IsValid)
             return found.VariableName;

        var fieldSignatureVarName = context.Naming.SyntheticVariable($"{fieldNameAsValidIdentifier}_Signature", ElementKind.MemberReference);
         var fieldRefVarName = context.Naming.SyntheticVariable(fieldNameAsValidIdentifier, ElementKind.Field);
         context.Generate($"""
                           BlobBuilder {fieldSignatureVarName} = new();
                           new BlobEncoder({fieldSignatureVarName}).Field().{fieldType.Expression};
                           var {fieldRefVarName} = metadata.AddMemberReference({declaringType}, metadata.GetOrAddString("{fieldName}"), metadata.GetOrAddBlob({fieldSignatureVarName}));
                           """);

         context.WriteNewLine();

         context.DefinitionVariables.RegisterNonMethod(declaringType.Expression, fieldName, VariableMemberKind.Field, fieldRefVarName);

         return fieldRefVarName;
    }

    public string ResolveEventField(IEventSymbol eventSymbol)
    {
        if (!eventSymbol.IsDefinedInCurrentAssembly(context))
            throw new InvalidOperationException($"Event field {eventSymbol.Name} must be defined in the current assembly.");
        
        var found = context.DefinitionVariables.GetVariable(eventSymbol.Name, VariableMemberKind.Field, eventSymbol.ContainingType.OriginalDefinition.ToDisplayString());
        found.ThrowIfVariableIsNotValid();

        return Utils.MakeGenericTypeIfAppropriate(context, eventSymbol, eventSymbol.Name) ?? found.VariableName;
    }

    public string ImportReference(string expression) => expression; // In SRM this is a noop

    public string MakeGeneticInstanceMethod(string methodReferenceVariable, string methodName, IReadOnlyList<ResolvedType> resolvedTypeArguments)
    {
        var tbf = new MethodDefinitionVariable(VariableMemberKind.MethodInstantiation, "parent?", methodName, [], resolvedTypeArguments.Select(rt => rt.Expression).ToArray());
        var methodVariableName = context.Naming.SyntheticVariable(methodName, ElementKind.GenericInstance);
        var instantiationVar = TypeSystemHelpers.FindOrRegisterVariable(context, resolvedTypeArguments, tbf, methodVariableName, methodReferenceVariable, static (ctx, typeArguments, methodSpecificationVar, openMethodVar) =>
        {
            ctx.Generate($$"""
                           MethodSpecificationHandle {{methodSpecificationVar}}; 
                           {
                               var tempMethodSignature = new BlobEncoder(new BlobBuilder()).MethodSpecificationSignature({{typeArguments.Count}});
                               {{
                                   string.Join('\n', typeArguments.Select(typeArgument => $"tempMethodSignature.AddArgument().{typeArgument};"))
                               }}
                               {{methodSpecificationVar}} = metadata.AddMethodSpecification({{openMethodVar}}, metadata.GetOrAddBlob(tempMethodSignature.Builder));
                           }
                           """);
            ctx.WriteNewLine();
        });
            
        return  instantiationVar.VariableName;
    }

    public string MapSpecificAttributes(IMethodSymbol method) => method.IsExtern ? "MethodAttributes.PinvokeImpl" : string.Empty;

    internal MethodDefinitionVariable LookupRegisteredMethod(string declaringTypeName, string methodName,  IReadOnlyList<ParameterSpec> parameters, IReadOnlyList<string> typeParameters)
    {
        var methodReferenceToFind = new MethodDefinitionVariable(
                                            VariableMemberKind.MethodReference,
                                            declaringTypeName,
                                            methodName,
                                            parameters.Select(p => p.ElementType.Expression).ToArray(),
                                            typeParameters.ToArray());

        var found = context.DefinitionVariables.GetMethodVariable(methodReferenceToFind);
        return found.IsValid ?  (MethodDefinitionVariable) found : MethodDefinitionVariable.MethodNotFound;
    }

    #region Non public members
    
    private static string ParameterExpressionFor(SystemReflectionMetadataContext context, ParameterSpec p, int blockFirstLine, [CallerLineNumber] int callerLineNumber = 0)
    {
        using var _ = LineInformationTracker.Track(context, p.RelatedSyntaxNode, callerLineNumber - blockFirstLine);
        return $"""parameters.AddParameter().{p.ElementTypeResolver?.Invoke(context, p) ?? p.ElementType.Expression};""";
    }

    #endregion
}
