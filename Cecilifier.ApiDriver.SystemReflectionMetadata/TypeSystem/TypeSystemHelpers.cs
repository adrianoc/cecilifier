using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.Misc;
using Cecilifier.Core.Naming;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;
using Microsoft.CodeAnalysis;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata.TypeSystem;

public static class TypeSystemHelpers
{
    public static DefinitionVariable NewMethodSignature(SystemReflectionMetadataContext context, IMethodSymbol method)
    {
        var methodSignatureVariableToFind = method.AsMethodDefinitionVariable(VariableMemberKind.MethodSignature);

        var methodSignatureVarName = context.Naming.SyntheticVariable($"{method.Name}Signature", ElementKind.MemberReference);
        var methodSignatureVar = FindOrRegisterVariable(context, method, methodSignatureVariableToFind, methodSignatureVarName, null!, static (ctx, method, methodSignatureVarName, _) =>
        {
            var isInstanceMethod = !method.IsStatic 
                                   && method.MethodKind != MethodKind.LocalFunction // local functions are always declared as static (we don't support capturing variables)
                                   && method.MethodKind != MethodKind.FunctionPointerSignature; // Function pointers are always static
            var methodSignatureBlobVar = ctx.Naming.SyntheticVariable($"{method.ToValidVariableName()}BlobBuilder", ElementKind.MemberReference);

            var requiredModifierOrEmpty = string.Empty;
            if (method.ReturnsByRefReadonly || method.OriginalDefinition.ReturnsByRefReadonly)
            {
                var inAttributeVariable = ctx.TypedTypeResolver.Resolve(ctx.RoslynTypeSystem.ForType(typeof(InAttribute).FullName!), ResolveTargetKind.TypeReference);
                requiredModifierOrEmpty = $"returnEncoder.CustomModifiers().AddModifier({inAttributeVariable}, isOptional: false);\n";
            }

            ctx.Generate($$"""
                           var {{methodSignatureBlobVar}} = new BlobBuilder();{{Utils.GetCallLine(out var blockFirstLine)}}

                           new BlobEncoder({{methodSignatureBlobVar}}).
                               MethodSignature(isInstanceMethod: {{isInstanceMethod.ToKeyword()}}, genericParameterCount: {{method.TypeArguments.Length}}).
                               Parameters({{method.Parameters.Length}},
                                   returnEncoder => 
                                   {
                                       {{requiredModifierOrEmpty}}returnEncoder.{{ctx.TypedTypeResolver.Resolve(method.OriginalDefinition.ReturnType, method.ToTypeResolutionContext())}};
                                   },
                                   parameterEncoder =>
                                   {
                                       {{string.Join('\n', method.OriginalDefinition.Parameters.Select(p => ParameterExpressionFor(ctx, p, ref blockFirstLine)))}}
                                   });
                                   
                           var {{methodSignatureVarName}} = metadata.GetOrAddBlob({{methodSignatureBlobVar}});
                           """);
            ctx.WriteNewLine();
        });        
        
        return methodSignatureVar;
    }
    
    public static DefinitionVariable FindOrRegisterVariable<TTypeArgumentsState>(SystemReflectionMetadataContext context, TTypeArgumentsState typeArgumentsState, MethodDefinitionVariable tbf, string variableNameToRegister, string openMethodVar, Action<SystemReflectionMetadataContext, TTypeArgumentsState, string, string> action)
    {
        var instantiationVar = context.DefinitionVariables.GetMethodVariable(tbf);
        if (!instantiationVar.IsValid)
        {
            action(context, typeArgumentsState, variableNameToRegister, openMethodVar);
            instantiationVar = context.DefinitionVariables.RegisterMethod(tbf.WithVariableName(variableNameToRegister));
        }

        return instantiationVar;
    }
    
    /// <summary>
    /// Returns the expression used to add the specified parameter
    ///
    /// It assumes a `parameterEncoder` variable to which the parameter
    /// will be added is in scope.
    /// </summary>
    /// <param name="ctx">Visitor context.</param>
    /// <param name="p">Parameter</param>
    /// <param name="blockFirstLine">Used to calculate the correct cecilified line number in scenarios in which this method is called multiple times in a string interpolation.</param>
    /// <param name="callerLine">Used to compute an offset as <paramref name="callerLine"/>-<paramref name="blockFirstLine"/> to be added to the cecilified line.</param>
    /// <returns></returns>
    internal static string ParameterExpressionFor(SystemReflectionMetadataContext ctx, IParameterSymbol p, ref int blockFirstLine, [CallerLineNumber] int callerLine = 0)
    {
        var resolvedParameterType = ctx.TypedTypeResolver.Resolve(p.Type, new TypeResolutionContext(ResolveTargetKind.Parameter, TypeResolutionOptionsFor(p)));
        using var _ = LineInformationTracker.Track(ctx, p.DeclaringSyntaxReferences.FirstOrDefault(), callerLine - blockFirstLine);
        blockFirstLine--; // decrement the block first line exactly the # of added lines so multiple class to this method in a string interpolation will produce the 
                          // correct line for each of them. 
        return p.HasExplicitDefaultValue 
            ? $"""metadata.AddConstant(parameterEncoder.AddParameter().{resolvedParameterType}, {p.ExplicitDefaultValue});""" 
            : $"""parameterEncoder.AddParameter().{resolvedParameterType};""";
    }
    
    private static TypeResolutionOptions TypeResolutionOptionsFor(IParameterSymbol parameter)
    {
        var byRefState= parameter.RefKind != RefKind.None 
            ? TypeResolutionOptions.IsByRef 
            : TypeResolutionOptions.None;
            
        return (parameter.Type.IsValueType ? TypeResolutionOptions.IsValueType : TypeResolutionOptions.None) | byRefState;
    }
}
