using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Cecilifier.ApiDriver.SystemReflectionMetadata.CustomAttributes;
using Cecilifier.ApiDriver.SystemReflectionMetadata.DelayedDefinitions;
using Cecilifier.ApiDriver.SystemReflectionMetadata.TypeSystem;
using Cecilifier.Core;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.ApiDriver.Attributes;
using Cecilifier.Core.ApiDriver.DefinitionsFactory;
using Cecilifier.Core.AST;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.Misc;
using Cecilifier.Core.Naming;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using CustomAttributeNamedArgument = Cecilifier.Core.ApiDriver.Attributes.CustomAttributeNamedArgument;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata;

internal class SystemReflectionMetadataDefinitionsFactory : DefinitionsFactoryBase, IApiDriverDefinitionsFactory
{
    public string MappedTypeModifiersFor(INamedTypeSymbol type, SyntaxTokenList modifiers) => RoslynToApiDriverModifiers(type, modifiers);

    public IEnumerable<string> Type(
                        IVisitorContext context, 
                        MemberDefinitionContext definitionContext, 
                        string typeNamespace, string attrs, 
                        ITypeSymbol? baseType, 
                        bool isStructWithNoFields, 
                        IEnumerable<ITypeSymbol> interfaces,
                        IEnumerable<TypeParameterSyntax>? ownTypeParameters, 
                        IEnumerable<TypeParameterSyntax> outerTypeParameters, 
                        params TypeLayoutProperty[] layoutProperties)
    {
        var typeParameters = (ownTypeParameters ?? []).ToList();
        
        var fixedTypeName = definitionContext.Name.GenericTypeNameFor(typeParameters);
        var typeVar = definitionContext.DefinitionVariable;
        var resolutionScope = definitionContext.ParentDefinitionVariable ?? "mainModuleHandle";
        yield return $"""
                      // Add a type reference for the new type. Types/Member references to the new type uses this.
                      var {typeVar} = metadata.AddTypeReference({resolutionScope}, metadata.GetOrAddString("{typeNamespace}"), metadata.GetOrAddString("{fixedTypeName}"));
                      """.Indented();
        
        if (typeParameters.Count > 0)
        {
            var parentName = context.SemanticModel.GetDeclaredSymbol(typeParameters.First())?.ContainingType.OriginalDefinition.ToDisplayString() ?? throw new Exception();
            DefineGenericTypeParametersVariables(context, parentName, typeParameters.Select(tp => tp.Identifier.ValueText));
        }
        
        
        // We need to pass the handle of the 1st field/method defined in the module so we need to postpone the type generation after we have visited all types/members.
        TypedContext(context).DelayedDefinitionsManager.RegisterTypeDefinition(typeVar, definitionContext.Kind, DefineDelayed);
        void DefineDelayed(SystemReflectionMetadataContext ctx, ref TypeDefinitionRecord typeRecord)
        {
            string? firstFieldHandle = null;
            for(int i = 0; i < typeRecord.Fields.Count; i++)
            {
                var field = typeRecord.Fields[i];
                
                var fieldHandle = field.DefinitionFunction(field);
                firstFieldHandle ??= fieldHandle;
            }

            typeRecord.TypeDefinitionVariable = ctx.Naming.Type(definitionContext.Identifier, ToTypeElementKind(definitionContext.Kind));
            LineInformationTracker.AssociateWith(ctx, typeRecord.TypeReferenceVariable, typeRecord.TypeDefinitionVariable);
            
            ctx.Generate($"""
                                    var {typeRecord.TypeDefinitionVariable} = metadata.AddTypeDefinition(
                                                                  {attrs},
                                                                  metadata.GetOrAddString("{typeNamespace}"),
                                                                  metadata.GetOrAddString("{fixedTypeName}"),
                                                                  { (baseType == null ? "default" : context.TypeResolver.Resolve(baseType!, ResolveTargetKind.TypeReference)) },
                                                                  fieldList: {firstFieldHandle ?? ApiDriverConstants.FieldDefinitionTableNextAvailableEntry},
                                                                  methodList: {typeRecord.FirstMethodHandle ?? ApiDriverConstants.MethodDefinitionTableNextAvailableEntry});
                                    """.Indented());
            ctx.WriteNewLine();
            
            // Add attributes to the type definition
            foreach (var attributeEmitter in typeRecord.Attributes)
            {
                attributeEmitter(ctx, typeRecord.TypeDefinitionVariable);
            }
            
            foreach (var property in typeRecord.Properties)
            {
                // process each property passing the type definition variable (as opposed to the type reference variable) 
                property.Processor(ctx, property.Name, property.DefinitionVariable, property.DeclaringTypeName, property.Parameters, property.Type);
            }
            
            var firstProperty = typeRecord.Properties.FirstOrDefault();
            if (firstProperty.IsValid)
            {
                ctx.Generate($"metadata.AddPropertyMap({typeRecord.TypeDefinitionVariable}, {firstProperty.DefinitionVariable});");
                ctx.WriteNewLine();
            }
            
            foreach (var eventRecord in typeRecord.Events)
            {
                // process each event passing the type definition variable 
                eventRecord.Processor(ctx, eventRecord.Name, eventRecord.DefinitionVariable, eventRecord.DeclaringTypeName);
            }
            
            var firstEvent = typeRecord.Events.FirstOrDefault();
            if (firstEvent.IsValid)
            {
                ctx.Generate($"metadata.AddEventMap({typeRecord.TypeDefinitionVariable}, {firstEvent.DefinitionVariable});");
                ctx.WriteNewLine();
            }
            
            if (definitionContext.ParentDefinitionVariable != null)
            {
                var parentTypeDefinitionVariable =  ctx.DelayedDefinitionsManager.GetTypeDefinitionVariableFromTypeReferenceVariable(definitionContext.ParentDefinitionVariable);
                ctx.Generate($"metadata.AddNestedType({typeRecord.TypeDefinitionVariable}, {parentTypeDefinitionVariable});"); // type is an inner type
                ctx.WriteNewLine();
            }

            if (layoutProperties.Length > 0)
            {
                var packingSize = layoutProperties.SingleOrDefault(p => p.Kind == TypeLayoutPropertyKind.PackingSize).Value;
                var clasSize = layoutProperties.SingleOrDefault(p => p.Kind == TypeLayoutPropertyKind.ClassSize).Value;
                
                ctx.Generate($"metadata.AddTypeLayout({typeRecord.TypeDefinitionVariable}, {packingSize}, {clasSize});");
                ctx.WriteNewLine();
            }
            
            foreach(var itf in interfaces)
            {
                context.Generate($"metadata.AddInterfaceImplementation({typeRecord.TypeDefinitionVariable}, {context.TypeResolver.Resolve(itf, ResolveTargetKind.TypeReference)});");
                context.WriteNewLine();
            }

            ctx.DelayedDefinitionsManager.RegisterTypeParameters([.. outerTypeParameters, .. typeParameters], typeRecord.TypeDefinitionVariable, TypeParameterOwnerKind.Type, typeRecord.Index);
            ctx.WriteNewLine();
        }
    }

    public IEnumerable<string> Type(IVisitorContext context, MemberDefinitionContext definitionContext, string typeNamespace, string attrs, ResolvedType? baseType, bool isStructWithNoFields, IEnumerable<ResolvedType> interfaces, IEnumerable<string>? ownTypeParameters, IEnumerable<string>? outerTypeParameters, params TypeLayoutProperty[] properties)
    {
        var typeParameters = (ownTypeParameters ?? []).ToList();
        
        var fixedTypeName = typeParameters.Count > 0 ? $"{definitionContext.Name}`{typeParameters.Count}": definitionContext.Name;
        var typeVar = definitionContext.DefinitionVariable;
        var resolutionScope = definitionContext.ParentDefinitionVariable ?? "mainModuleHandle";
        yield return $"""
                      // Add a type reference for the new type. Types/Member references to the new type uses this.
                      var {typeVar} = metadata.AddTypeReference({resolutionScope}, metadata.GetOrAddString("{typeNamespace}"), metadata.GetOrAddString("{fixedTypeName}"));
                      """.Indented();
        
        DefineGenericTypeParametersVariables(context, definitionContext.Identifier, typeParameters);
        
        // We need to pass the handle of the 1st field/method defined in the module so we need to postpone the type generation after we have visited all types/members.
        TypedContext(context).DelayedDefinitionsManager.RegisterTypeDefinition(typeVar, definitionContext.Kind, DefineDelayed);
        
        //TODO: Refactor to eliminate code duplication from the other Type() method.
        void DefineDelayed(SystemReflectionMetadataContext ctx, ref TypeDefinitionRecord typeRecord)
        {
            string? firstFieldHandle = null;
            for(int i = 0; i < typeRecord.Fields.Count; i++)
            {
                var field = typeRecord.Fields[i];
                
                var fieldHandle = field.DefinitionFunction(field);
                firstFieldHandle ??= fieldHandle;
            }
            
            typeRecord.TypeDefinitionVariable = ctx.Naming.Type(definitionContext.Identifier, ToTypeElementKind(typeRecord.Kind));
            ctx.Generate($"""
                          var {typeRecord.TypeDefinitionVariable} = metadata.AddTypeDefinition(
                                                                                    {attrs},
                                                                                    metadata.GetOrAddString("{typeNamespace}"),
                                                                                    metadata.GetOrAddString("{fixedTypeName}"),
                                                                                    { (baseType == null ? "default" : baseType.Value.Expression)},
                                                                                    fieldList: {firstFieldHandle ?? ApiDriverConstants.FieldDefinitionTableNextAvailableEntry},
                                                                                    methodList: {typeRecord.FirstMethodHandle ?? ApiDriverConstants.MethodDefinitionTableNextAvailableEntry}); 
                          """.Indented());
            ctx.WriteNewLine();
            
            // Add attributes to the type definition
            foreach (var attributeEmitter in typeRecord.Attributes)
            {
                attributeEmitter(ctx, typeRecord.TypeDefinitionVariable);
            }
            
            foreach (var property in typeRecord.Properties)
            {
                // process each property passing the type definition variable (as opposed to the type reference variable) 
                property.Processor(ctx, property.Name, property.DefinitionVariable, property.DeclaringTypeName, property.Parameters, property.Type);
            }
            
            var firstProperty = typeRecord.Properties.FirstOrDefault();
            if (firstProperty.IsValid)
            {
                ctx.Generate($"metadata.AddPropertyMap({typeRecord.TypeDefinitionVariable}, {firstProperty.DefinitionVariable});");
                ctx.WriteNewLine();
            }
            
            foreach (var eventRecord in typeRecord.Events)
            {
                // process each event passing the type definition variable 
                eventRecord.Processor(ctx, eventRecord.Name, eventRecord.DefinitionVariable, eventRecord.DeclaringTypeName);
            }
            
            var firstEvent = typeRecord.Events.FirstOrDefault();
            if (firstEvent.IsValid)
            {
                ctx.Generate($"metadata.AddEventMap({typeRecord.TypeDefinitionVariable}, {firstEvent.DefinitionVariable});");
                ctx.WriteNewLine();
            }
            
            if (definitionContext.ParentDefinitionVariable != null)
            {
                var parentTypeDefinitionVariable =  ctx.DelayedDefinitionsManager.GetTypeDefinitionVariableFromTypeReferenceVariable(definitionContext.ParentDefinitionVariable);
                ctx.Generate($"metadata.AddNestedType({typeRecord.TypeDefinitionVariable}, {parentTypeDefinitionVariable});"); // type is an inner type
                ctx.WriteNewLine();
            }

            if (properties.Length > 0)
            {
                var packingSize = properties.SingleOrDefault(p => p.Kind == TypeLayoutPropertyKind.PackingSize).Value;
                var clasSize = properties.SingleOrDefault(p => p.Kind == TypeLayoutPropertyKind.ClassSize).Value;
                
                ctx.Generate($"metadata.AddTypeLayout({typeRecord.TypeDefinitionVariable}, {packingSize}, {clasSize});");
                ctx.WriteNewLine();
            }
            
            foreach(var itf in interfaces)
            {
                context.Generate($"metadata.AddInterfaceImplementation({typeRecord.TypeDefinitionVariable}, {itf.Expression});");
                context.WriteNewLine();
            }

            ctx.DelayedDefinitionsManager.RegisterTypeParameters([.. outerTypeParameters ?? Array.Empty<string>(), .. typeParameters], typeRecord.TypeDefinitionVariable, TypeParameterOwnerKind.Type, typeRecord.Index);
            ctx.WriteNewLine();
        }
    }

    private ElementKind ToTypeElementKind(MemberKind memberKind) => memberKind switch
    {
        MemberKind.Struct => ElementKind.Struct,
        MemberKind.Class => ElementKind.Class,
        MemberKind.Enum => ElementKind.Enum,
        MemberKind.Interface => ElementKind.Interface,
        MemberKind.Delegate => ElementKind.Delegate,
        
        _ => throw new ArgumentOutOfRangeException(nameof(memberKind), memberKind, null)
    };

    public void UpdateBaseTypeIfNeeded(IVisitorContext context, ITypeSymbol typeSymbol, string typeDefinitionVariable)
    {
        // No op on SRM.
    }

    public IEnumerable<string> Method(IVisitorContext context, IMethodSymbol methodSymbol, BodiedMemberDefinitionContext bodiedMemberDefinitionContext, string methodName, string methodModifiers, IList<TypeParameterSyntax> typeParameters)
    {
        DefineGenericTypeParametersVariables(context, methodSymbol.OriginalDefinition.ToDisplayString(), typeParameters.Select(tp => tp.Identifier.ValueText));

        // Resolve the method to make sure there's a method ref available (this will be used to fulfill any references to this method)
        context.MemberResolver.ResolveMethod(methodSymbol);

        // register all parameters so we can reference them when emitting the method body
        foreach (var parameter in methodSymbol.Parameters)
        {
            // This is a hack. SRM accesses parameters by index, and Cecilifier does not have a way to pass that index around; it only has variable names,
            // so we record the `index` of the parameter as the variable name.
            // Code that emits Ldarg/Starg/etc will use this `name` (actually the parameter index) as its operand (this is similar to the way we handle local variables)
            context.DefinitionVariables.RegisterNonMethod(methodSymbol.ToDisplayString(), parameter.Name, VariableMemberKind.Parameter, parameter.AdjustedParameterIndex().ToString());
        }

        var memberParentDefinitionVariable = bodiedMemberDefinitionContext.Member.ParentDefinitionVariable ?? throw new ArgumentNullException(nameof(bodiedMemberDefinitionContext.Member.ParentDefinitionVariable));
        var delayedDefinitionsManager = TypedContext(context).DelayedDefinitionsManager;
        delayedDefinitionsManager.RegisterMethodDefinition(memberParentDefinitionVariable,bodiedMemberDefinitionContext.Member.DefinitionVariable, (ctx, methodRecord) =>
        {
            EmitLocalVariables(ctx, bodiedMemberDefinitionContext.Member.Identifier, in methodRecord);
            
            var methodSignatureVar = ctx.DefinitionVariables.GetMethodVariable(methodSymbol.AsMethodDefinitionVariable(VariableMemberKind.MethodSignature));
            Debug.Assert(methodSignatureVar.IsValid);

            using var _ = LineInformationTracker.TrackRelated(ctx, methodRecord.MethodVariable); 
            var methodDefVar = bodiedMemberDefinitionContext.IlContext!.AssociatedMethodVariable;
            var bodyOffset = methodSymbol.ContainingType.TypeKind == TypeKind.Interface || methodSymbol.IsExtern || methodSymbol.IsAbstract
                                            ? "-1" 
                                            : $"methodBodyStream.AddMethodBody({bodiedMemberDefinitionContext.IlContext.VariableName}, localVariablesSignature: {methodRecord.LocalSignatureHandleVariable})";
            
            var firstParameterHandle = AddParametersMetadata(ctx, methodSymbol.Parameters.Select(p => p.Name));
            var methodImplAttributes = "MethodImplAttributes.IL | MethodImplAttributes.Managed".AppendEnumFlag(GetMethodImplementationFlagsStringFrom(methodSymbol.MethodImplementationFlags));
            ctx.Generate($"""
                          var {methodDefVar}  = metadata.AddMethodDefinition(
                                                    {methodModifiers},
                                                    {methodImplAttributes},
                                                    metadata.GetOrAddString("{methodName}"),
                                                    {methodSignatureVar.VariableName},
                                                    {bodyOffset},
                                                    parameterList: {firstParameterHandle});
                          """);
            ctx.WriteNewLine();
            ctx.WriteNewLine();
            
            ctx.DefinitionVariables.ExecuteDependentRegistrations(methodDefVar);
            delayedDefinitionsManager.RegisterTypeParameters(typeParameters, methodDefVar, TypeParameterOwnerKind.Method, methodRecord.Index);
            
            return methodDefVar;
        });
        
        yield break;
 
        static string GetMethodImplementationFlagsStringFrom(MethodImplAttributes methodImplAttributes)
        {
            StringBuilder result = new();
            const string enumName = nameof(MethodImplAttributes);
            // Ignore 0, since both MethodImplAttributes.IL and MethodImplAttributes.Managed have this value and both
            // are mapped to IL name :( (we hard code these two flags in the code - see the caller of this method)
            foreach (var enumMember in Enum.GetValues<MethodImplAttributes>().Where(em => em != 0))
            {
                if (methodImplAttributes.HasFlag(enumMember))
                {
                    result.AppendEnumFlag($"{enumName}.{enumMember}");
                }
            }
            
            return result.ToString();
        }
    }

    public IEnumerable<string> Method(IVisitorContext context,
        BodiedMemberDefinitionContext definitionContext,
        string declaringTypeName,
        string methodModifiers,
        IReadOnlyList<ParameterSpec> parameters,
        IList<string> typeParameters,
        Func<IVisitorContext, ResolvedType> returnTypeResolver,
        out MethodDefinitionVariable methodDefinitionVariable)
    {
        // Some parts of the code assumes that once this method returns the variable specified in 'definitionContext.Member.DefinitionVariable`
        // have been defined.
        // Since in SRM the definition of that variable will be postponed to the end of the processing (see 'DelayedDefinitionManager') when this
        // method returns, a variable to store a 'method reference' have been registered instead so we check if that 'method reference' has already
        // been registered and do not schedule another registration/processing for the method.
        methodDefinitionVariable = ((SystemReflectionMetadataMemberResolver) context.MemberResolver).LookupRegisteredMethod(declaringTypeName, definitionContext.Member.Name, parameters, typeParameters.AsReadOnly());
        if (methodDefinitionVariable.IsValid)
            return Array.Empty<string>();
        
        DefineGenericTypeParametersVariables(context, definitionContext.Member.Identifier, typeParameters);
        
        var methodRefVar = context.MemberResolver.ResolveMethod(
                                                            declaringTypeName,
                                                            definitionContext.Member.ParentDefinitionVariable,
                                                            definitionContext.Member.Name,
                                                            returnTypeResolver(context),
                                                            parameters,
                                                            typeParameters.ToArray(),
                                                            definitionContext.Options);

        methodDefinitionVariable = context.DefinitionVariables.FindByVariableName<MethodDefinitionVariable>(methodRefVar) ?? MethodDefinitionVariable.MethodNotFound;
        
        // register all parameters so we can reference them when emitting the method body
        RegisterMethodParameters(context, definitionContext, parameters);

        Debug.Assert(definitionContext.Member.ParentDefinitionVariable != null);
        TypedContext(context).DelayedDefinitionsManager.RegisterMethodDefinition(definitionContext.Member.ParentDefinitionVariable, definitionContext.Member.DefinitionVariable, (ctx, methodRecord) =>
        {
            EmitLocalVariables(ctx, definitionContext.Member.Identifier, in methodRecord);
            
            var methodReferenceToFind = new MethodDefinitionVariable(
                                                VariableMemberKind.MethodSignature,
                                                declaringTypeName,
                                                definitionContext.Member.Name,
                                                parameters.Select(p => p.ElementType.Expression).ToArray(),
                                                typeParameters.ToArray());

            var methodSignatureVar = ctx.DefinitionVariables.GetMethodVariable(methodReferenceToFind);
            methodSignatureVar.ThrowIfVariableIsNotValid($"Method={declaringTypeName}.{definitionContext.Member.Name}");
            
            var methodDefVar = definitionContext.Member.DefinitionVariable;
            using var _ = LineInformationTracker.TryTrackRelated(ctx, definitionContext.Member.DefinitionVariable);
            var firstParameterHandle = AddParametersMetadata(ctx, parameters.Select(p => p.Name));

            var methodBodyOffset = definitionContext.IlContext != null
                                                ? $"methodBodyStream.AddMethodBody({definitionContext.IlContext.VariableName}, localVariablesSignature: {methodRecord.LocalSignatureHandleVariable})"
                                                : "-1"; // ilcontext is null meaning the method don't have a body whence offset should be set to -1
            
            ctx.Generate($"""
                          var {methodDefVar}  = metadata.AddMethodDefinition(
                                                    {methodModifiers},
                                                    { "MethodImplAttributes.IL | MethodImplAttributes.Managed".AppendEnumFlagConditional("MethodImplAttributes.Runtime", definitionContext.Options.HasFlag(MemberOptions.IsRuntime)) },
                                                    metadata.GetOrAddString("{definitionContext.Member.Name}"),
                                                    {methodSignatureVar.VariableName},
                                                    {methodBodyOffset},
                                                    parameterList: {firstParameterHandle});
                          """);
            ctx.WriteNewLine();
            ctx.WriteNewLine();
            
            var toBeRegistered = new MethodDefinitionVariable(
                                        VariableMemberKind.Method,
                                        declaringTypeName,
                                        definitionContext.Member.Name,
                                        parameters.Select(p => p.ElementType.Expression).ToArray(),
                                        [], //TODO: This seems wrong. If the method is generic shouldn't we pass the generic type parameters?
                                        methodDefVar);
            
            ctx.DefinitionVariables.RegisterMethod(toBeRegistered);
            ctx.DelayedDefinitionsManager.RegisterTypeParameters(typeParameters, methodDefVar, TypeParameterOwnerKind.Method, methodRecord.Index);
            ctx.DefinitionVariables.ExecuteDependentRegistrations(methodDefVar);
            
            return methodDefVar;
        });
        
        return [];
    }

    public string Constructor(IVisitorContext context, BodiedMemberDefinitionContext definitionContext, string typeName, bool isStatic, string methodAccessibility, ParameterSpec[] parameters)
    {
        var voidType = context.TypeResolver.Resolve(context.RoslynTypeSystem.SystemVoid, ResolveTargetKind.ReturnType);
        var ctorMethodRefVar = context.MemberResolver.ResolveMethod(definitionContext.Member.ContainingTypeName, definitionContext.Member.ParentDefinitionVariable, definitionContext.Member.Name, voidType, parameters, [], MemberOptions.None);

        var nameAsIdentifier = typeName.ToValidIdentifier();
        var parameterCtorSignatureVar = context.Naming.SyntheticVariable($"{nameAsIdentifier}_ctorSignature", ElementKind.MemberReference);

        context.Generate(
            $$"""
              var {{parameterCtorSignatureVar}} = new BlobBuilder();{{Utils.GetCallLine(out var blockFirstLine)}}
              new BlobEncoder({{parameterCtorSignatureVar}})
                     .MethodSignature(isInstanceMethod: {{(!isStatic).ToKeyword()}})
                     .Parameters({{parameters.Length}}, returnType => returnType.Void(), parameters => 
                     {{{Utils.GetCallLine(out var line)}}
                     {{  
                         string.Join('\n', parameters.Select(p =>
                         {
                             using var _ = LineInformationTracker.Track(context, p.RelatedSyntaxNode, line - blockFirstLine--);
                             return $"""parameters.AddParameter().{p.ElementType};""";
                         }))
                     }} 
                     });
              """);
        context.WriteNewLine();
        
        RegisterMethodParameters(context, definitionContext, parameters);
        
        var parentDefinitionVariable = definitionContext.Member.ParentDefinitionVariable ?? throw new ArgumentNullException(nameof(definitionContext.Member.ParentDefinitionVariable));
        TypedContext(context).DelayedDefinitionsManager.RegisterMethodDefinition(parentDefinitionVariable, definitionContext.Member.DefinitionVariable, (ctx, methodRecord) =>
        {
            EmitLocalVariables(ctx, "ctor", in methodRecord);
            
            var ctorBodyOffset = definitionContext.IlContext != null                
                 ? $"methodBodyStream.AddMethodBody({definitionContext.IlContext.VariableName}, localVariablesSignature: {methodRecord.LocalSignatureHandleVariable})"
                 : "-1"; // ilcontext is null meaning the method don't have a body whence we need to set offset to -1
            
            var ctorDefVar = ctx.Naming.SyntheticVariable($"{nameAsIdentifier}_Ctor", ElementKind.MemberReference);
            var ctorAttributes = "MethodImplAttributes.IL | MethodImplAttributes.Managed".AppendEnumFlagConditional("MethodImplAttributes.Runtime", definitionContext.Options.HasFlag(MemberOptions.IsRuntime));
            ctx.Generate($"""
                 var {ctorDefVar} = metadata.AddMethodDefinition(
                                           {(isStatic ? "MethodAttributes.Private | MethodAttributes.Static" : methodAccessibility)} | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                                           {ctorAttributes},
                                           metadata.GetOrAddString("{(isStatic ? ".cctor" : ".ctor")}"),
                                           metadata.GetOrAddBlob({parameterCtorSignatureVar}),
                                           {ctorBodyOffset},
                                           parameterList: {methodRecord.FirstParameterHandle});
                 """);
            
            ctx.WriteNewLine();
            ctx.WriteNewLine();
            return ctorDefVar;
        });

        return ctorMethodRefVar;
    }

    public IEnumerable<string> Parameter(IVisitorContext context, ParameterSpec parameterSpec, string memberVar, string paramVar)
    {
        throw new NotImplementedException();
    }

    public IEnumerable<string> Field(IVisitorContext context, in MemberDefinitionContext definitionContext, ISymbol fieldOrEvent, ITypeSymbol fieldType, string fieldAttributes, bool isVolatile, bool isByRef, in FieldInitializationData initializer = default)
    {
        var resolutionOptions = fieldType.ElementTypeSymbolOf().IsValueType ? TypeResolutionOptions.IsValueType : TypeResolutionOptions.None | (isByRef ? TypeResolutionOptions.IsByRef : TypeResolutionOptions.None);
        var resolvedType = context.TypeResolver.Resolve(fieldType, new TypeResolutionContext(ResolveTargetKind.Field, resolutionOptions));
        return Field(context, definitionContext, fieldOrEvent.ContainingType.ToDisplayString(), resolvedType,  fieldAttributes, isVolatile, isByRef, initializer);
    }

    public IEnumerable<string> Field(IVisitorContext context, MemberDefinitionContext definitionContext, string declaringTypeName, ResolvedType fieldType, string fieldAttributes, bool isVolatile, bool isByRef, FieldInitializationData initializer = default)
    {
        Debug.Assert(definitionContext.ParentDefinitionVariable != null);
        
        var fieldEncoderVar = context.Naming.SyntheticVariable($"{definitionContext.Identifier}_Encoder", ElementKind.Field);
        
        Buffer16<string> exps = new();
        byte expCount = 0;
        exps[expCount++] = $"var {fieldEncoderVar} = new BlobEncoder(new BlobBuilder()).Field();".Indented();
        if (isVolatile)
        {
            var details = fieldType.GetDetails<ResolvedTypeDetails>();
            var signatureTypeEncoderVar =  context.Naming.SyntheticVariable($"{definitionContext.Identifier}_TypeEncoder", ElementKind.Field);
            exps[expCount++] = $"""
                                var {signatureTypeEncoderVar} = {fieldEncoderVar}.{details.TypeEncoderProvider};
                                {signatureTypeEncoderVar}.CustomModifiers().AddModifier({context.TypeResolver.Resolve(context.RoslynTypeSystem.ForType(typeof(IsVolatile).FullName), ResolveTargetKind.TypeReference)}, isOptional: false);
                                {signatureTypeEncoderVar}.{details.MethodBuilder};
                                """.Indented();
        }
        else
        {
            exps[expCount++] = $"{fieldEncoderVar}.{fieldType.Expression};".Indented();
        }
        
        //Define a field reference and register it.
        exps[expCount++] = $"""var {definitionContext.DefinitionVariable} = metadata.AddMemberReference({definitionContext.ParentDefinitionVariable}, metadata.GetOrAddString("{definitionContext.Name}"), metadata.GetOrAddBlob({fieldEncoderVar}.Builder));""".Indented();
        exps[expCount++] = ""; // this will force a new line to be added.
        context.DefinitionVariables.RegisterNonMethod(declaringTypeName, definitionContext.Name, VariableMemberKind.Field, definitionContext.DefinitionVariable);
        
        var toAdd = new FieldDefinitionRecord(fieldRecord =>
        {
            using var _ = LineInformationTracker.TryTrackRelated(context, definitionContext.DefinitionVariable);
            
            Buffer16<string> expsDef = new();
            byte expCountDef = 0;

            var fieldVariableName = context.Naming.SyntheticVariable($"{definitionContext.Identifier}", ElementKind.Field);
            var varPrefix = fieldRecord.Index == 0 || initializer || fieldRecord.Attributes.Count > 0 ? $"var {fieldVariableName} = " : "";
            expsDef[expCountDef++] = $"""{varPrefix}metadata.AddFieldDefinition({fieldAttributes}, metadata.GetOrAddString("{definitionContext.Name}"), metadata.GetOrAddBlob({fieldEncoderVar}.Builder));""".Indented();
            if (initializer.ConstantValue != null)
            {
                expsDef[expCountDef++] = $"metadata.AddConstant({fieldVariableName}, {initializer.ConstantValue});{Environment.NewLine}";
            }
            else if (initializer.InitializationData?.Length > 0)
            {
                var initializationByteArrayAsString = new StringBuilder();
                foreach (var itemValue in initializer.InitializationData)
                {
                    initializationByteArrayAsString.Append($"0x{itemValue:x2},");
                }

                expsDef[expCountDef++] = $"metadata.AddFieldRelativeVirtualAddress({fieldVariableName}, mappedFieldData.Count);{Environment.NewLine}";
                expsDef[expCountDef++] = $"mappedFieldData.WriteBytes((ImmutableArray<byte>) [{initializationByteArrayAsString}]);{Environment.NewLine}";
            }
            
            Span<string> span = expsDef;
            context.Generate(span.Slice(0, expCountDef).ToArray());
            foreach (var attributeEmitter in fieldRecord.Attributes)
            {
                attributeEmitter(context, fieldVariableName);
            }
            
            return fieldRecord.Index == 0 ? fieldVariableName : null;
        });

        TypedContext(context).DelayedDefinitionsManager.RegisterFieldDefinition(definitionContext.ParentDefinitionVariable, toAdd);
        
        Span<string> span = exps;
        return span.Slice(0, expCount).ToArray();
    }

    public IEnumerable<string> FieldReference(IVisitorContext context, string fieldReferenceVariable, string fieldName, ResolvedType fieldType, in ResolvedType declaringType)
    {
        Buffer16<string> exps = new();
        var count = -1;

        var tempSignatureVarName = context.Naming.SyntheticVariable($"{fieldName.ToValidIdentifier()}FieldSig", ElementKind.MemberReference);
        exps[++count] = $"var {tempSignatureVarName} = new BlobEncoder(new BlobBuilder()).Field();";
        exps[++count] = $"{tempSignatureVarName}.{fieldType.Expression};".Indented();
        exps[++count] = $"""var {fieldReferenceVariable} = metadata.AddMemberReference({declaringType.Expression}, metadata.GetOrAddString("{fieldName}"), metadata.GetOrAddBlob({tempSignatureVarName}.Builder));""";
        Span<string> span = exps;
        
        return span.Slice(0, count + 1).ToArray();
    }

    public IEnumerable<string> MethodBody(IVisitorContext context, string methodName, IlContext ilContext, Span<LocalVariableDefinitionContext> localVariables, InstructionRepresentation[] instructions)
    {
        var exps = new List<string>(instructions.Length);
        
        var tagToLabelVariable = new Dictionary<string, string>();
        // emit an instruction for each instruction that has a 'Tag'
        foreach (var instruction in instructions.Where(inst => !inst.Ignore))
        {
            if (instruction.Tag == null)
                continue;

            var labelVariable = context.Naming.SyntheticVariable(instruction.Tag, ElementKind.Label) ?? throw new ArgumentNullException("context.Naming.SyntheticVariable(instruction.Tag, ElementKind.Label)");
            exps.Add(context.ApiDriver.EmitDefineLabel(context, ilContext, labelVariable));
            tagToLabelVariable[instruction.Tag] = labelVariable;
        }
        
        foreach (var instruction in instructions.Where(inst => !inst.Ignore))
        {
            if (instruction.Tag != null)
            {
                var labelVariable = tagToLabelVariable[instruction.Tag];
                
                exps.Add(context.ApiDriver.EmitMarkLabel(context, ilContext, labelVariable));
            }

            exps.Add(instruction.BranchTargetTag != null 
                ? context.ApiDriver.EmitCilBranchInstruction(context, ilContext, instruction.OpCode, tagToLabelVariable[instruction.BranchTargetTag]) 
                : context.ApiDriver.EmitCilInstruction(context, ilContext, instruction.OpCode, instruction.Operand));
        }

        foreach (var localVariable in localVariables)
        {
            TypedContext(context).DelayedDefinitionsManager.RegisterLocalVariable(localVariable, (ctx, localVariableEncoderVar, localVarType) =>
            {
                ctx.Generate($"{localVariableEncoderVar}.AddVariable().{localVarType};");
                ctx.WriteNewLine();
            });
        }
    
        return exps.ToArray();
    }

    public DefinitionVariable LocalVariable(IVisitorContext context, in LocalVariableDefinitionContext localVariableDefinitionContext)
    {
        var variableIndex = TypedContext(context).DelayedDefinitionsManager.RegisterLocalVariable(localVariableDefinitionContext, (ctx, localVariableEncoderVar, localVarType) =>
        {
            ctx.Generate($"{localVariableEncoderVar}.AddVariable().{localVarType};");
            ctx.WriteNewLine();
        });

        // This is a hack. SRM accesses local variables by index, and Cecilifier does not have a way to pass that index around; it only has variable names,
        // so we record the `index` of the local variable as the variable name.
        // Code that emits Ldloc/Stloc/etc will pass a CilFieldHandle() with this `name` (actually the local variable index) as its value
        return context.DefinitionVariables.RegisterNonMethod(string.Empty, localVariableDefinitionContext.Name, VariableMemberKind.LocalVariable, variableIndex.ToString());
    }

    public IEnumerable<string> Property(IVisitorContext context, BodiedMemberDefinitionContext definitionContext, string declaringTypeName, List<ParameterSpec> propertyParameters, ResolvedType propertyType)
    {
        var propertySignatureTempVar =  context.Naming.SyntheticVariable($"{definitionContext.Member.Name}BlobBuilder", ElementKind.Method);

        var definitionsManager = TypedContext(context).DelayedDefinitionsManager;
        
        definitionsManager.RegisterProperty(definitionContext.Member.Name, definitionContext.Member.DefinitionVariable, declaringTypeName, propertyParameters, propertyType, 
             static (context,  propertyName, propertyDefinitionVariable, declaringTypeName, parameters, propertyType) =>
                            { 
                                var getterTbf = new MethodDefinitionVariable(declaringTypeName, $"get_{propertyName}", parameters.Select(p => p.ElementType.Expression).ToArray(), []);
                                var setterTbf = new MethodDefinitionVariable(declaringTypeName, $"set_{propertyName}", [.. parameters.Select(p => p.ElementType.Expression), propertyType.Expression], []);
                                
                                var getterMethodVariable = context.DefinitionVariables.GetMethodVariable(getterTbf);
                                var setterMethodVariable = context.DefinitionVariables.GetMethodVariable(setterTbf);

                                foreach (var accessor in new[] {(getterMethodVariable, "Getter"), (setterMethodVariable, "Setter") })
                                {
                                    if (!accessor.Item1.IsValid)
                                        continue;

                                    using var _ = LineInformationTracker.TrackRelated(context, accessor.Item1.VariableName); 
                                    context.Generate($"""
                                                      // Associate method {accessor.Item1.MemberName} with property {propertyName}
                                                      metadata.AddMethodSemantics(
                                                                      {propertyDefinitionVariable},
                                                                      MethodSemanticsAttributes.{accessor.Item2},
                                                                      {accessor.Item1.VariableName});
                                                      """);
                                    
                                    context.DefinitionVariables.ExecuteDependentRegistrations(propertyDefinitionVariable);
                                    context.WriteNewLine();
                                }
                            });
        
        return [$$"""
                var {{propertySignatureTempVar}} = new BlobBuilder();
                new BlobEncoder({{propertySignatureTempVar}}).PropertySignature(isInstanceProperty: {{((definitionContext.Options & MemberOptions.Static) == 0).ToKeyword()}}).Parameters({{propertyParameters.Count}},
                                                                    returnType => returnType.{{propertyType}},
                                                                    parameters =>  
                                                                    {
                                                                        {{ string.Join('\n', propertyParameters.Select(p => $"parameters.AddParameter().{p.ElementType};")) }}
                                                                    });
                
                var {{definitionContext.Member.DefinitionVariable}} = metadata.AddProperty(PropertyAttributes.None, metadata.GetOrAddString("{{definitionContext.Member.Name}}"), metadata.GetOrAddBlob({{propertySignatureTempVar}}));
                """.Indented()];
    }

    public IEnumerable<string> Event(IVisitorContext context, BodiedMemberDefinitionContext eventSpec, string declaringTypeName, ResolvedType eventType, string addAccessorVariable, string removeAccessorVariable)
    {
        TypedContext(context).DelayedDefinitionsManager.RegisterEvent(eventSpec.Member.Name, eventSpec.Member.DefinitionVariable, declaringTypeName, 
            static (context,  eventName, eventDefinitionVariable, declaringTypeName) =>
        {
            var addMethodVariable = context.DefinitionVariables.GetVariable($"add_{eventName}", VariableMemberKind.Method, declaringTypeName);
            var removeMethodVariable = context.DefinitionVariables.GetVariable($"remove_{eventName}", VariableMemberKind.Method, declaringTypeName);

            foreach (var accessor in new[] {(addMethodVariable, "Adder"), (removeMethodVariable, "Remover") })
            {
                if (!accessor.Item1.IsValid)
                    continue;
                
                context.Generate($"""
                                  // Associate method {accessor.Item1.MemberName} with event {eventName}
                                  metadata.AddMethodSemantics(
                                                  {eventDefinitionVariable},
                                                  MethodSemanticsAttributes.{accessor.Item2},
                                                  {accessor.Item1.VariableName});
                                  """);
                
                context.DefinitionVariables.ExecuteDependentRegistrations(eventDefinitionVariable);
                context.WriteNewLine();
            }
        });
        
        return [$$"""var {{eventSpec.Member.DefinitionVariable}} = metadata.AddEvent(EventAttributes.None, metadata.GetOrAddString("{{eventSpec.Member.Name}}"), {{eventType}});""".Indented()];
    }

    public IEnumerable<string> Attribute(IVisitorContext context, IMethodSymbol attributeCtor, string attributeVarBaseName, string attributeTargetVar, VariableMemberKind targetKind, params CustomAttributeArgument[] arguments)
    {
        // to ensure the relationship of one attribute encoder per attribute ctor we register one variable per encoder (using a synthetic member name that includes the ctor args/properties/fields)
        var syntheticMemberName = $"EncoderName{arguments.Select(arg => arg.GetHashCode()).Aggregate(0, (acc, curr) => acc ^ curr * 327)}";
        var attributeEncoderVariable = context.DefinitionVariables.GetVariable(syntheticMemberName, VariableMemberKind.None, attributeVarBaseName);
        if (!attributeEncoderVariable.IsValid)
        {
            var attributeEncoderVariableName = context.Naming.SyntheticVariable($"{attributeVarBaseName}_blobEncoder", ElementKind.MemberReference);
            var attributeEncoder = new AttributeEncoder(context, attributeEncoderVariableName, attributeCtor.ContainingType.Name);
            var namedArguments = arguments.OfType<CustomAttributeNamedArgument>().ToList();
            var encodedArguments = attributeEncoder.Encode(arguments.Except(namedArguments).ToList(), namedArguments);
            yield return $"""
                          // encoded attribute arguments
                          { encodedArguments }
                          """.Indented();

            attributeEncoderVariable = context.DefinitionVariables.RegisterNonMethod(attributeVarBaseName, syntheticMemberName, VariableMemberKind.None, attributeEncoderVariableName);
        }
        
        var resolvedAttrCtor = context.MemberResolver.ResolveMethod(attributeCtor);
        if (targetKind == VariableMemberKind.Type || targetKind == VariableMemberKind.Field)
        {
            TypedContext(context).DelayedDefinitionsManager.AddAttributeEmitterToCurrentMember(targetKind, (ctx, typeDefinitionVariable) =>
            {
                AddAttributeTo(ctx, typeDefinitionVariable, resolvedAttrCtor, attributeEncoderVariable);
            });
        }
        else
        {
            // in cases which the target of the attribute is not a type/field (i.e. it is a method, etc), the target member
            // may not have been processed yet (i.e. we only have a type/member reference at this point), so a callback is
            // registered to be invoked when the that member is processed and it's safe to reference its registered variable.
            // The same approach could be used with types/fields but that would require that the variable name used to hold the
            // type definition to be known up-front adding complexity, so in that case we simply delegate to `DelayedDefinitionManager`
            context.DefinitionVariables.RegisterDependentOnRegistration(attributeTargetVar, context, (ctx, state) =>
            {
                Debug.Assert(state != null);
                var target = (NonTypeAttributeTargetState) state;
                AddAttributeTo(ctx, target.AttributeTarget, target.ResolvedAttributeCtor, target.AttributeEncoderVariable);
            }, new NonTypeAttributeTargetState(attributeTargetVar, resolvedAttrCtor, attributeEncoderVariable.VariableName));
        }

        static void AddAttributeTo(IVisitorContext ctx, string targetVariable, string resolvedAttributeCtor, string attributeEncoderVariable)
        {
            var attr= $"""
                       metadata.AddCustomAttribute(
                                parent: {targetVariable},
                                constructor: {resolvedAttributeCtor},
                                value: metadata.GetOrAddBlob({attributeEncoderVariable}.Builder));
                       """.Indented();
            ctx.Generate(attr);
            ctx.WriteNewLine();
        }
    }

    public void OverrideBaseMethod(IVisitorContext context, string overriderMethodVar, string? overridenMethod) { /*NOOP on SRM */}

    public IEnumerable<string> PInvoke(IVisitorContext context, string moduleName, string methodVar, string methodName, ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
    {
        var methodImportAttributes = DllImportProcessor.MethodImportAttributesFrom(customAttributeArguments);
        var entryPoint = DllImportProcessor.EntryPoint(customAttributeArguments, methodName);
        context.DefinitionVariables.RegisterDependentOnRegistration(methodVar, context, (ctx, _) =>
        {
            // retrieve the variable for the native module, if other pinvokes targetting the module has already been processed.
            var moduleVar = GetOrRegisterModuleReference(ctx, moduleName);
            moduleVar.ThrowIfVariableIsNotValid($"Unable to find/register variable for module {moduleName}");

            ctx.Generate($"""
                            metadata.AddMethodImport(
                                    method: {methodVar},
                                    attributes: {methodImportAttributes},
                                    name: metadata.GetOrAddString({entryPoint}),
                                    module: {moduleVar.VariableName});                        
                            """);
        }, null);

        return [];
        
        static DefinitionVariable GetOrRegisterModuleReference(IVisitorContext context, string moduleName)
        {
            var moduleVar = context.DefinitionVariables.GetVariable($"module-{moduleName}",  VariableMemberKind.ModuleReference);
            if (moduleVar.IsValid)
                return moduleVar;
            
            var moduleVarName = context.Naming.SyntheticVariable($"{Path.GetFileNameWithoutExtension(moduleName)}ModuleRef", ElementKind.None);
            context.Generate($"""var {moduleVarName} = metadata.AddModuleReference(metadata.GetOrAddString("{moduleName}"));""");
            context.WriteNewLine();

            return context.DefinitionVariables.RegisterNonMethod(string.Empty, moduleName, VariableMemberKind.ModuleReference, moduleVarName);
        }
    }

    IEnumerable<string> IApiDriverDefinitionsFactory.SetStructLayoutAttribute(IVisitorContext context, string structDefinitionVariable, TypeLayoutProperty[] properties)
    {
        return Array.Empty<string>();
    }

    private SystemReflectionMetadataContext TypedContext(IVisitorContext context) => ((SystemReflectionMetadataContext) context);
    
    static void EmitLocalVariables(SystemReflectionMetadataContext context, string methodName, ref readonly MethodDefinitionRecord methodRecord)
    {
        var locals = methodRecord.LocalVariables;
        if (locals.Count == 0)
            return;

        var encoderVar = context.Naming.SyntheticVariable($"{methodName}_Encoder", ElementKind.LocalVariable);
        context.Generate($"LocalVariablesEncoder {encoderVar} = new BlobEncoder(new BlobBuilder()).LocalVariableSignature({locals.Count});");
        context.WriteNewLine();
        
        foreach (var local in locals)
        {
            using LineInformationTracker tracker = local.DeclarationNode == null ? new() : LineInformationTracker.Track(context, local.DeclarationNode);
            local.EmitFunction(context, encoderVar, local.Type);
        }
        
        methodRecord.LocalSignatureHandleVariable = context.Naming.SyntheticVariable($"{methodName}_Signature", ElementKind.LocalVariable);
        context.WriteNewLine();
        context.Generate($"var {methodRecord.LocalSignatureHandleVariable} = metadata.AddStandaloneSignature(metadata.GetOrAddBlob({encoderVar}.Builder));");
        context.WriteNewLine();
    }

    private static string AddParametersMetadata(SystemReflectionMetadataContext ctx, IEnumerable<string> parameters)
    {
        var parameterList = parameters.ToList();
        if (parameterList.Count == 0)
            return "MetadataTokens.ParameterHandle(metadata.GetRowCount(TableIndex.Param) + 1)";

        var firstParameterHandle = ctx.Naming.SyntheticVariable(parameterList[0], ElementKind.Parameter);
        ctx.Generate($"""var {firstParameterHandle} = """);
        for(int i = 0; i < parameterList.Count; i++)
        {
            ctx.Generate($"""metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("{parameterList[i]}"), {i+1});""", i != 0);
            ctx.WriteNewLine();
        }
        return firstParameterHandle;
    }

    private static void DefineGenericTypeParametersVariables(IVisitorContext context, string parentName, IEnumerable<string> typeParamList)
    {
        int i = 0;
        foreach(var typeParameter in typeParamList)
        {
            // register a variable representing the type parameter; uses its index as its name since in SRM the type parameter is represented by its index. 
            context.DefinitionVariables.RegisterNonMethod(parentName, typeParameter, VariableMemberKind.TypeParameter, i++.ToString());
        }
    }
    
    private static void RegisterMethodParameters(IVisitorContext context, BodiedMemberDefinitionContext definitionContext, IReadOnlyList<ParameterSpec> parameters)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            context.DefinitionVariables.RegisterNonMethod(definitionContext.Member.Identifier,  parameters[i].Name, VariableMemberKind.Parameter, $"{i + 1}");
        }
    }
}

file record struct NonTypeAttributeTargetState (string AttributeTarget, string ResolvedAttributeCtor, string AttributeEncoderVariable);
