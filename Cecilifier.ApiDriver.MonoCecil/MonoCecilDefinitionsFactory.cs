using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Cecilifier.Core;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.ApiDriver.Attributes;
using Cecilifier.Core.ApiDriver.DefinitionsFactory;
using Cecilifier.Core.ApiDriver.Handles;
using Cecilifier.Core.AST;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.Misc;
using Cecilifier.Core.Naming;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;
using Mono.Cecil;
using CustomAttributeArgument = Cecilifier.Core.ApiDriver.Attributes.CustomAttributeArgument;
using CustomAttributeNamedArgument = Cecilifier.Core.ApiDriver.Attributes.CustomAttributeNamedArgument;

namespace Cecilifier.ApiDriver.MonoCecil;

internal class MonoCecilDefinitionsFactory : DefinitionsFactoryBase, IApiDriverDefinitionsFactory
{
    public string MappedTypeModifiersFor(INamedTypeSymbol type, SyntaxTokenList modifiers) => RoslynToApiDriverModifiers(type, modifiers);

    public IEnumerable<string> Type(
                                IVisitorContext context, 
                                MemberDefinitionContext definitionContext, 
                                string typeNamespace, 
                                string attrs, 
                                ITypeSymbol? baseType, 
                                bool isStructWithNoFields, 
                                IEnumerable<ITypeSymbol> interfaces,
                                IEnumerable<TypeParameterSyntax>? ownTypeParameters, 
                                IEnumerable<TypeParameterSyntax> outerTypeParameters, 
                                params TypeLayoutProperty[] layoutProperties)
    {
        var typeName = definitionContext.Name;
        var typeVar = definitionContext.DefinitionVariable;
        
        var typeParamList = ownTypeParameters?.ToArray() ?? [];
        typeName = typeName.GenericTypeNameFor(typeParamList);

        var exps = new List<string>();
        ResolvedType resolvedBaseType = baseType == null || (baseType is INamedTypeSymbol { IsGenericType: true } genericInstance && genericInstance.TypeArguments.Any(t => t.TypeKind == TypeKind.TypeParameter))
                ? null
                : context.TypeResolver.Resolve(baseType, ResolveTargetKind.TypeReference);

        var typeDefExp = $"var {typeVar} = new TypeDefinition(\"{typeNamespace}\", \"{typeName}\", {attrs}{(resolvedBaseType != null ? $", {resolvedBaseType}" : "")})";
        if (layoutProperties.Length > 0)
        {
            exps.Add($"{typeDefExp} {{ {string.Join(',', layoutProperties.Select(p => $"{p.Kind} = {p.Value}"))} }};");
        }
        else
        {
            exps.Add($"{typeDefExp};");
        }

        var outerTypeParametersArray = outerTypeParameters.ToArray(); // include type parameters from outer types.
        ProcessGenericTypeParameters(typeVar, context, outerTypeParametersArray.Concat(typeParamList).ToArray(), exps);
            
        foreach (var itf in interfaces)
        {
            exps.Add($"{typeVar}.Interfaces.Add(new InterfaceImplementation({context.TypeResolver.Resolve(itf, ResolveTargetKind.TypeReference)}));");
        }

        if (definitionContext.ParentDefinitionVariable != null)
            exps.Add($"{definitionContext.ParentDefinitionVariable}.NestedTypes.Add({typeVar});"); // type is an inner type 
        else
            exps.Add($"assembly.MainModule.Types.Add({typeVar});");

        if (isStructWithNoFields)
        {
            exps.Add($"{typeVar}.ClassSize = 1;");
            exps.Add($"{typeVar}.PackingSize = 0;");
        }

        return exps;
    }
    
    public IEnumerable<string> Type(IVisitorContext context, MemberDefinitionContext definitionContext, string typeNamespace, string attrs, ResolvedType? baseType, bool isStructWithNoFields, IEnumerable<ResolvedType> interfaces, IEnumerable<string>? ownTypeParameters, IEnumerable<string>? outerTypeParameters, params TypeLayoutProperty[] layoutProperties)
    {
        List<string> exps = [$"""var {definitionContext.DefinitionVariable} = new TypeDefinition(string.Empty, "{definitionContext.Name.GenericTypeNameFor(ownTypeParameters)}", TypeAttributes.NotPublic | TypeAttributes.AutoLayout | TypeAttributes.AnsiClass | TypeAttributes.BeforeFieldInit | TypeAttributes.Sealed, {context.TypeResolver.Bcl.System.ValueType});"""];
        foreach (var typeParameterName in ownTypeParameters ?? Array.Empty<string>())
        {
            var typeParameterVar = context.Naming.SyntheticVariable(typeParameterName, ElementKind.GenericParameter);
            exps.Add(CecilDefinitionsFactory.GenericParameter(context, $"{definitionContext.Identifier}", definitionContext.DefinitionVariable, typeParameterName, typeParameterVar));
            exps.Add($"""{definitionContext.DefinitionVariable}.GenericParameters.Add({typeParameterVar});""");
        }
        exps.Add($"assembly.MainModule.Types.Add({definitionContext.DefinitionVariable});\n");
        
        return exps;
    }
    
    public void UpdateBaseTypeIfNeeded(IVisitorContext context, ITypeSymbol typeSymbol, string typeDefinitionVariable)
    {
        // we postpone setting the base type because it may depend on generic parameters defined in the class itself (for instance 'class C<T> : Base<T> {}')
        // and these are introduced by the code in ApiDefinitionsFactory.Type() which it itself the call expecting the base type. 
        if (typeSymbol.BaseType is not { IsGenericType: true })
            return;

        var resolvedBaseType = context.TypeResolver.Resolve(typeSymbol.BaseType, ResolveTargetKind.TypeReference);
        context.Generate($"{typeDefinitionVariable}.BaseType = {resolvedBaseType};");
    }

    public IEnumerable<string> Method(IVisitorContext context, IMethodSymbol methodSymbol, BodiedMemberDefinitionContext bodiedMemberDefinitionContext, string methodName, string methodModifiers, IList<TypeParameterSyntax> typeParameters)
    {
        var exps = new List<string>();

        var resolvedReturnType = context.TypeResolver.Resolve(methodSymbol.ReturnType, methodSymbol.ToTypeResolutionContext());
        var refReturn = methodSymbol.ReturnsByRef || methodSymbol.ReturnsByRefReadonly;
        if (refReturn)
            resolvedReturnType = context.TypeResolver.MakeByRefType(resolvedReturnType);

        // for type parameters we may need to postpone setting the return type (using void as a placeholder, since we need to pass something) until the generic parameters has been
        // handled. This is required because the type parameter may be defined by the method being processed.
        exps.Add($"var {bodiedMemberDefinitionContext.Member.DefinitionVariable} = new MethodDefinition(\"{methodName}\", {methodModifiers}, {(methodSymbol.ReturnType.IsTypeParameterOrIsGenericTypeReferencingTypeParameter() ? context.TypeResolver.Bcl.System.Void : resolvedReturnType)});");
        ProcessGenericTypeParameters(bodiedMemberDefinitionContext.Member.DefinitionVariable, context, typeParameters, exps);
        if (methodSymbol.ReturnType.IsTypeParameterOrIsGenericTypeReferencingTypeParameter())
        {
            resolvedReturnType = context.TypeResolver.Resolve(methodSymbol.ReturnType, methodSymbol.ToTypeResolutionContext());
            exps.Add($"{bodiedMemberDefinitionContext.Member.DefinitionVariable}.ReturnType = {(refReturn ? context.TypeResolver.MakeByRefType(resolvedReturnType) : resolvedReturnType)};");
        }

        exps.Add($"{context.DefinitionVariables.GetLastOf(VariableMemberKind.Type).VariableName}.Methods.Add({bodiedMemberDefinitionContext.Member.DefinitionVariable});");
        if (methodSymbol is { IsAbstract: false, IsExtern: false })
        {
            exps.Add($"{bodiedMemberDefinitionContext.Member.DefinitionVariable}.Body.InitLocals = {(!methodSymbol.TryGetAttribute<SkipLocalsInitAttribute>(out _)).ToString().ToLower()};");
        }
        return exps;
    }
    
    public IEnumerable<string> Method(IVisitorContext context,
        BodiedMemberDefinitionContext definitionContext,
        string declaringTypeName,
        string methodModifiers,
        IReadOnlyList<ParameterSpec> parameters,
        IList<string> typeParameters,
        Func<IVisitorContext, ResolvedType> returnTypeResolver,
        out MethodDefinitionVariable methodVariable)
    {
        var exps = new List<string>();

        Func<IVisitorContext, ResolvedType> f = returnTypeResolver; 
        if ((definitionContext.Options & MemberOptions.InitOnly) == MemberOptions.InitOnly)
        {
            returnTypeResolver = ctx => $"new RequiredModifierType({context.TypeResolver.Resolve(ctx.RoslynTypeSystem.ForType(typeof(IsExternalInit).FullName), in TypeResolution.DefaultContext)}, {f(ctx)})";
        }
        
        // if the method has type parameters we need to postpone setting the return type (using void as a placeholder, since we need to pass something) until the generic parameters has been
        // handled. This is required because the type parameter may be defined by the method being processed which introduces a chicken and egg problem.
        exps.Add($"var {definitionContext.Member.DefinitionVariable} = new MethodDefinition(\"{definitionContext.Member.Name}\", {methodModifiers}, {(typeParameters.Count == 0 ? returnTypeResolver(context) : context.TypeResolver.Bcl.System.Void)});");
        ProcessGenericTypeParameters(definitionContext.Member.DefinitionVariable, context, definitionContext.Member.Identifier, typeParameters, exps);
        if (typeParameters.Count > 0)
            exps.Add($"{definitionContext.Member.DefinitionVariable}.ReturnType = {returnTypeResolver(context)};");

        if (definitionContext.Options.HasFlag(MemberOptions.IsRuntime))
        {
            exps.Add($"{definitionContext.Member.DefinitionVariable}.IsRuntime = true;");    
        }
        
        exps.Add($"{definitionContext.Member.DefinitionVariable}.HasThis = {(!definitionContext.Options.HasFlag(MemberOptions.Static)).ToKeyword()};");    
        exps.Add($"{definitionContext.Member.DefinitionVariable}.IsStatic = {definitionContext.Options.HasFlag(MemberOptions.Static).ToKeyword()};");    
        
        foreach (var parameter in parameters)
        {
            var paramVar = context.Naming.SyntheticVariable(parameter.Name, ElementKind.Parameter);
            var parameterExp = Parameter(context, parameter, definitionContext.Member.DefinitionVariable, paramVar);
           
            context.DefinitionVariables.RegisterNonMethod(definitionContext.Member.Identifier, parameter.Name, VariableMemberKind.Parameter, paramVar);
            exps.AddRange(parameterExp);
        }

        if (definitionContext.Member.ParentDefinitionVariable != null)
        {
            methodVariable = context.DefinitionVariables.RegisterMethod(declaringTypeName, definitionContext.Member.Name, parameters.Select(p => p.RegistrationTypeName).ToArray()!, typeParameters.ToArray(), definitionContext.Member.DefinitionVariable);
            exps =
            [
                ..exps,
                $"{definitionContext.Member.ParentDefinitionVariable}.Methods.Add({definitionContext.Member.DefinitionVariable});",
            ];
        }
        else
            methodVariable = MethodDefinitionVariable.MethodNotFound;

        return exps;
    }

    public IEnumerable<string> Parameter(IVisitorContext context, ParameterSpec parameterSpec, string memberVar, string paramVar)
    {
        var exps = new List<string>();

        var parameterType = parameterSpec.ElementTypeResolver != null ? parameterSpec.ElementTypeResolver(context, parameterSpec) : parameterSpec.ElementType;
        exps.Add($"var {paramVar} = {ParameterDoesNotHandleParamsKeywordOrDefaultValue(context.TypeResolver, parameterSpec.Name, parameterSpec.RefKind, parameterType, parameterSpec.Attributes)};");
        if (!string.IsNullOrWhiteSpace(parameterSpec.ParamsAttributeName))
        {
            exps.Add($"{paramVar}.CustomAttributes.Add(new CustomAttribute(assembly.MainModule.Import(typeof({parameterSpec.ParamsAttributeName}).GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, new Type[0], null))));");
        }

        if (parameterSpec.DefaultValue.Present)
            exps.Add($"{paramVar}.Constant = {parameterSpec.DefaultValue.Value ?? "null" };");

        exps.Add($"{memberVar}.Parameters.Add({paramVar});");

        return exps;
    }

    public IEnumerable<string> FieldReference(IVisitorContext context, string fieldReferenceVariable, string fieldName, ResolvedType fieldType, in ResolvedType declaringType)
    {
        return
        [
            $"""var {fieldReferenceVariable} = new FieldReference("{fieldName}", {fieldType}, {declaringType.Expression});"""
        ];
    }
    
    public IEnumerable<string> MethodBody(IVisitorContext context, string methodName, IlContext ilContext, Span<LocalVariableDefinitionContext> localVariables, InstructionRepresentation[] instructions) => MethodBodyCore(context, methodName, ilContext, localVariables.ToArray(), instructions);

    public string Constructor(IVisitorContext context, BodiedMemberDefinitionContext definitionContext, string typeName, bool isStatic, string methodAccessibility, ParameterSpec[] parameters)
    {
        var ctorName = Utils.ConstructorMethodName(isStatic);
        context.DefinitionVariables.RegisterMethod(typeName, ctorName, parameters.Select(p => p.RegistrationTypeName).ToArray()!, [], definitionContext.Member.DefinitionVariable);

        var exps = new List<string>();
        exps.Add($@"var {definitionContext.Member.DefinitionVariable} = new MethodDefinition(""{ctorName}"", {methodAccessibility} | MethodAttributes.HideBySig | {Constants.Cecil.CtorAttributes}, assembly.MainModule.TypeSystem.Void);");
        if (definitionContext.Options.HasFlag(MemberOptions.IsRuntime))
        {
            exps[^1] = exps[^1].Substring(0, exps[^1].Length - 1); // removes the last `;`
            exps.Add("{ IsRuntime = true };");
        }

        foreach (var parameter in parameters)
        {
            var paramVar = context.Naming.Parameter("ctor");
            exps.AddRange(Parameter(context, parameter, definitionContext.Member.DefinitionVariable, paramVar));
            context.DefinitionVariables.RegisterNonMethod(definitionContext.Member.Identifier, parameter.Name, VariableMemberKind.Parameter, paramVar);
        }
        exps.Add($"{definitionContext.Member.ParentDefinitionVariable}.Methods.Add({definitionContext.Member.DefinitionVariable});");
        
        context.Generate(exps);

        return definitionContext.Member.DefinitionVariable;
    }

    public IEnumerable<string> Field(IVisitorContext context, in MemberDefinitionContext definitionContext, ISymbol fieldOrEvent, ITypeSymbol fieldType, string fieldAttributes, bool isVolatile, bool isByRef, in FieldInitializationData initializer = default)
    {
        return Field(context, definitionContext, fieldOrEvent.ContainingType.ToDisplayString(), context.TypeResolver.Resolve(fieldType, ResolveTargetKind.Field), fieldAttributes, isVolatile, isByRef, initializer);
    }

    public IEnumerable<string> Field(IVisitorContext context, MemberDefinitionContext definitionContext, string declaringTypeName, ResolvedType fieldType, string fieldAttributes, bool isVolatile, bool isByRef, FieldInitializationData initializer = default)
    {
        if (isByRef)
            fieldType = context.TypeResolver.MakeByRefType(fieldType);
        
        context.DefinitionVariables.RegisterNonMethod(declaringTypeName, definitionContext.Name, VariableMemberKind.Field, definitionContext.DefinitionVariable);
        
        var resolvedFieldType = ProcessRequiredModifiers(context, fieldType, isVolatile);
        var fieldExp = $"var {definitionContext.DefinitionVariable} = new FieldDefinition(\"{definitionContext.Name}\", {fieldAttributes}, {resolvedFieldType})";
        List<string> exps = 
        [
            initializer.ConstantValue != null ? $"{fieldExp} {{ Constant = {initializer.ConstantValue} }} ;" : $"{fieldExp};",
            $"{definitionContext.ParentDefinitionVariable}.Fields.Add({definitionContext.DefinitionVariable});"
        ];

        if (initializer.InitializationData?.Length > 0)
        {
            var initializationByteArrayAsString = new StringBuilder();
            foreach (var itemValue in initializer.InitializationData)
            {
                initializationByteArrayAsString.Append($"0x{itemValue:x2},");
            }
        
            exps.Add($"{definitionContext.DefinitionVariable}.InitialValue = [ { initializationByteArrayAsString } ];");
        }

        return exps;
    }

    public DefinitionVariable LocalVariable(IVisitorContext context, in LocalVariableDefinitionContext localVariableDefinitionContext)
    {
        var cecilVarDeclName = context.Naming.SyntheticVariable(localVariableDefinitionContext.Name, ElementKind.LocalVariable);

        context.Generate($"var {cecilVarDeclName} = new VariableDefinition({localVariableDefinitionContext.Type});");
        context.WriteNewLine();
        context.Generate($"{localVariableDefinitionContext.MethodVariable}.Body.Variables.Add({cecilVarDeclName});");
        context.WriteNewLine();

        return context.DefinitionVariables.RegisterNonMethod(string.Empty, localVariableDefinitionContext.Name, VariableMemberKind.LocalVariable, cecilVarDeclName);
    }

    public IEnumerable<string> Property(IVisitorContext context, BodiedMemberDefinitionContext definitionContext, string declaringTypeName, List<ParameterSpec> propertyParameters, ResolvedType propertyType)
    {
        return [
            $"var {definitionContext.Member.DefinitionVariable} = new PropertyDefinition(\"{definitionContext.Member.Name}\", PropertyAttributes.None, {propertyType});",
            $"{definitionContext.Member.ParentDefinitionVariable}.Properties.Add({definitionContext.Member.DefinitionVariable});"
        ];
    }
    
    public IEnumerable<string> Attribute(IVisitorContext context, IMethodSymbol attributeCtor, string attributeVarBaseName, string attributeTargetVar,  VariableMemberKind targetKind, params CustomAttributeArgument[] arguments)
    {
        var attributeVar = context.Naming.SyntheticVariable(attributeVarBaseName, ElementKind.Attribute);
        var resolvedCtor = context.MemberResolver.ResolveMethod(attributeCtor);
        
        var namedArguments = arguments.OfType<CustomAttributeNamedArgument>().ToArray();
        var positionalArguments = arguments.Except(namedArguments).ToArray();

        var buffer = new Buffer256<string>();
        Span<string> exps = buffer;
        int expIndex = 0;
        exps[expIndex++] = $"var {attributeVar} = new CustomAttribute({resolvedCtor});";

        for(int i = 0; i < positionalArguments.Length; i++)
        {
            var attributeArgument = $"new CustomAttributeArgument({context.TypeResolver.Resolve(attributeCtor.Parameters[i].Type.OriginalDefinition, ResolveTargetKind.TypeReference)}, {CustomAttributeArgumentValueFor(context, positionalArguments[i].Value!)})";
            exps[expIndex++] = $"{attributeVar}.ConstructorArguments.Add({attributeArgument});";
        }
        expIndex += ProcessAttributeNamedArguments(context, exps.Slice(expIndex), attributeVar, namedArguments);
        
        exps[expIndex++] = $"{attributeTargetVar}.CustomAttributes.Add({attributeVar});";

        return exps.Slice(0, expIndex).ToArray();

        static int ProcessAttributeNamedArguments(IVisitorContext context, Span<string> exps, string customAttrVariable, ReadOnlySpan<CustomAttributeNamedArgument> namedArguments)
        {
            int i = 0;
            foreach (var namedArgument in namedArguments)
            {
                var container = (namedArgument.Kind == NamedArgumentKind.Field ? "Fields" : "Properties");
                var value = $"new CustomAttributeArgument({namedArgument.ResolvedType}, {CustomAttributeArgumentValueFor(context, namedArgument.Value!)})";
                exps[i++] = $"{customAttrVariable}.{container}.Add(new CustomAttributeNamedArgument(\"{namedArgument.Name}\", {value}));";
            }
            return i;
        }
    }

    public IEnumerable<string> Event(IVisitorContext context, BodiedMemberDefinitionContext eventSpec, string declaringTypeName, ResolvedType eventType, string addAccessorVariable, string removeAccessorVariable)
    {
        var evtDefVar = eventSpec.Member.DefinitionVariable;

        return 
        [
            $"var {evtDefVar} = new EventDefinition(\"{eventSpec.Member.Name}\", EventAttributes.None, {eventType.Expression});",
            $"{evtDefVar}.AddMethod = {addAccessorVariable};",
            $"{evtDefVar}.RemoveMethod = {removeAccessorVariable};",
            $"{eventSpec.Member.ParentDefinitionVariable}.Events.Add({evtDefVar});"
        ];
    }

    public void OverrideBaseMethod(IVisitorContext context, string overriderMethodVar, string? overridenMethod)
    {
        if (overridenMethod == null)
            return;
        
        context.Generate($"{overriderMethodVar}.Overrides.Add({overridenMethod});");
        context.WriteNewLine();
    }

    public IEnumerable<string> PInvoke(IVisitorContext context, string moduleName, string methodVar, string methodName, ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
    {
        var existingModuleVar = context.DefinitionVariables.GetVariable(moduleName, VariableMemberKind.ModuleReference);

        var moduleVar = existingModuleVar.IsValid
                                    ? existingModuleVar.VariableName
                                    : context.Naming.SyntheticVariable("dllImportModule", ElementKind.LocalVariable);

        var exps = new List<string>();
        if (!existingModuleVar.IsValid)
        {
            exps.AddRange([
                $"""var {moduleVar} = new ModuleReference("{moduleName}");""",
                $"assembly.MainModule.ModuleReferences.Add({moduleVar});"
            ]);
        }

        exps.AddRange([
            $"{methodVar}.PInvokeInfo = new PInvokeInfo({ PInvokeAttributesFrom(customAttributeArguments) }, { EntryPoint(customAttributeArguments) }, {moduleVar});",
            $"{methodVar}.Body = null;",
            $"{methodVar}.ImplAttributes = {MethodImplAttributes(customAttributeArguments)};",
        ]);

        context.DefinitionVariables.RegisterNonMethod("", moduleName, VariableMemberKind.ModuleReference, moduleVar);

        return exps;

        static string EntryPoint(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments) => $"""
                                                                                                     "{AttributePropertyOrDefaultValue(customAttributeArguments, "EntryPoint","") }"
                                                                                                     """;

        static string MethodImplAttributes(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var preserveSig = Boolean.Parse(AttributePropertyOrDefaultValue(customAttributeArguments, "PreserveSig", "true"));
            
            return preserveSig
                    ? "MethodImplAttributes.PreserveSig | MethodImplAttributes.Managed"
                    : "MethodImplAttributes.Managed";
        }

        static StringBuilder CallingConventionFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var callConventionSpan = AttributePropertyOrDefaultValue(customAttributeArguments, "CallingConvention", "Winapi").AsSpan();
            
            // ensures we use the enum member simple name; Parse() fails if we pass a qualified enum member
            var index = callConventionSpan.LastIndexOf('.');
            callConventionSpan = callConventionSpan.Slice(index + 1);
            
            return new StringBuilder(CallingConventionToCecil(Enum.Parse<CallingConvention>(callConventionSpan)));
        }

        static string CharSetFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var enumMemberName = AttributePropertyOrDefaultValue(customAttributeArguments, "CharSet", "None").AsSpan();

            // Only use the actual enum member name Parse() fails if we pass a qualified enum member
            var index = enumMemberName.LastIndexOf('.');
            enumMemberName = enumMemberName.Slice(index + 1);

            var charSet = Enum.Parse<CharSet>(enumMemberName);
            return charSet == CharSet.None ? string.Empty : $"PInvokeAttributes.CharSet{charSet}";
        }

        static string SetLastErrorFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var setLastError = bool.Parse(AttributePropertyOrDefaultValue(customAttributeArguments, "SetLastError", "false"));
            return setLastError ? "PInvokeAttributes.SupportsLastError" : string.Empty;
        }

        static string ExactSpellingFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var exactSpelling = bool.Parse(AttributePropertyOrDefaultValue(customAttributeArguments, "ExactSpelling", "false"));
            return exactSpelling ? "PInvokeAttributes.NoMangle" : string.Empty;
        }

        static string BestFitMappingFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var bestFitMapping = bool.Parse(AttributePropertyOrDefaultValue(customAttributeArguments, "BestFitMapping", "true"));
            return bestFitMapping ? "PInvokeAttributes.BestFitEnabled" : "PInvokeAttributes.BestFitDisabled";
        }

        static string ThrowOnUnmappableCharFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            var bestFitMapping = bool.Parse(AttributePropertyOrDefaultValue(customAttributeArguments, "ThrowOnUnmappableChar", "false"));
            return bestFitMapping ? "PInvokeAttributes.ThrowOnUnmappableCharEnabled" : "PInvokeAttributes.ThrowOnUnmappableCharDisabled";
        }

        // For more information and default values see
        // https://docs.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.dllimportattribute
        static string PInvokeAttributesFrom(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments)
        {
            return CallingConventionFrom(customAttributeArguments)
                    .AppendEnumFlag(CharSetFrom(customAttributeArguments))
                    .AppendEnumFlag(SetLastErrorFrom(customAttributeArguments))
                    .AppendEnumFlag(ExactSpellingFrom(customAttributeArguments))
                    .AppendEnumFlag(BestFitMappingFrom(customAttributeArguments))
                    .AppendEnumFlag(ThrowOnUnmappableCharFrom(customAttributeArguments))
                    .ToString();
        }

        static string AttributePropertyOrDefaultValue(ReadOnlySpan<CustomAttributeArgument> customAttributeArguments, string propertyName, string defaultValue)
        {
            return customAttributeArguments.ToArray().OfType<CustomAttributeNamedArgument>().FirstOrDefault(arg => arg.Name == propertyName)?.Value?.ToString() ?? defaultValue;
        }
        
        static string CallingConventionToCecil(CallingConvention callingConvention)
        {
            var pinvokeAttribute = callingConvention switch
            {
                CallingConvention.Cdecl => PInvokeAttributes.CallConvCdecl,
                CallingConvention.Winapi => PInvokeAttributes.CallConvWinapi,
                CallingConvention.FastCall => PInvokeAttributes.CallConvFastcall,
                CallingConvention.StdCall => PInvokeAttributes.CallConvStdCall,
                CallingConvention.ThisCall => PInvokeAttributes.CallConvThiscall,

                _ => throw new Exception($"Unexpected calling convention: {callingConvention}")
            };

            return $"PInvokeAttributes.{pinvokeAttribute.ToString()}";
        }
    }

    public IEnumerable<string> SetStructLayoutAttribute(IVisitorContext context, string structDefinitionVariable, TypeLayoutProperty[] properties)
    {
        return
        [
            $"{structDefinitionVariable}.ClassSize = { properties.SingleOrDefault(p => p.Kind == TypeLayoutPropertyKind.ClassSize).Value };",
            $"{structDefinitionVariable}.PackingSize = { properties.SingleOrDefault(p => p.Kind == TypeLayoutPropertyKind.PackingSize).Value };",
        ];
    }

    private static string CustomAttributeArgumentValueFor(IVisitorContext context, object argument)
    {
        if (argument is Array array)
        {
            if (array.Length == 0)
                return "new CustomAttributeArgument[0]";
            
            var sb = new StringBuilder("new [] {");
            foreach (CustomAttributeArgument arrayItem in array)
            {
                sb.Append($"new CustomAttributeArgument({context.TypeResolver.Resolve(context.RoslynTypeSystem.ForType(arrayItem.Value!.GetType().FullName), ResolveTargetKind.TypeReference)}, {CustomAttributeArgumentValueFor(context, arrayItem.Value)}), ");
            }
            sb.Remove(sb.Length - 2, 2); // Removes the last ", "
            sb.Append('}');
            
            return sb.ToString();
        }
        
        return argument.ValueText(true);
    }

    private static void ProcessGenericTypeParameters(string memberDefVar, IVisitorContext context, IList<TypeParameterSyntax> typeParamList, IList<string> exps)
    {
        // forward declare all generic type parameters to allow one type parameter to reference any of the others; this is useful in constraints for example:
        // class Foo<T,S> where T: S  { }
        var genericTypeParamEntries = ArrayPool<(string genParamDefVar, ITypeParameterSymbol typeParameterSymbol)>.Shared.Rent(typeParamList.Count);
        for (int i = 0; i < typeParamList.Count; i++)
        {
            using var _ = LineInformationTracker.Track(context, typeParamList[i], exps.Count);

            var symbol = context.SemanticModel.GetDeclaredSymbol(typeParamList[i]).EnsureNotNull();
            var genericParamName = typeParamList[i].Identifier.Text;

            var genParamDefVar = context.Naming.GenericParameterDeclaration(typeParamList[i]);
            exps.Add(GenericParameter(context, memberDefVar, genericParamName, genParamDefVar, symbol));
            genericTypeParamEntries[i] = (genParamDefVar, symbol);
        }

        for (int i = 0; i < typeParamList.Count; i++)
        {
            exps.Add($"{memberDefVar}.GenericParameters.Add({genericTypeParamEntries[i].genParamDefVar});");
            AddConstraints(genericTypeParamEntries[i].genParamDefVar, genericTypeParamEntries[i].typeParameterSymbol, typeParamList[i]);
        }

        ArrayPool<(string genParamDefVar, ITypeParameterSymbol typeParameterSymbol)>.Shared.Return(genericTypeParamEntries);

        void AddConstraints(string genParamDefVar, ITypeParameterSymbol typeParam, TypeParameterSyntax typeParameterSyntax)
        {
            if (typeParam.HasConstructorConstraint || typeParam.HasValueTypeConstraint) // struct constraint implies new()
            {
                exps.Add($"{genParamDefVar}.HasDefaultConstructorConstraint = true;");
            }

            if (typeParam.HasReferenceTypeConstraint)
            {
                exps.Add($"{genParamDefVar}.HasReferenceTypeConstraint = true;");
            }

            if (typeParam.HasValueTypeConstraint)
            {
                var systemValueTypeRef = context.TypeResolver.Bcl.System.ValueType;
                var constraintType = typeParam.HasUnmanagedTypeConstraint
                    ? $"{systemValueTypeRef}.MakeRequiredModifierType({context.TypeResolver.Resolve(context.RoslynTypeSystem.ForType<System.Runtime.InteropServices.UnmanagedType>(), ResolveTargetKind.TypeReference)})"
                    : systemValueTypeRef;

                exps.Add($"{genParamDefVar}.Constraints.Add(new GenericParameterConstraint({constraintType}));");
                exps.Add($"{genParamDefVar}.HasNotNullableValueTypeConstraint = true;");
            }

            if (typeParam.Variance == VarianceKind.In)
            {
                exps.Add($"{genParamDefVar}.IsContravariant = true;");
            }
            else if (typeParam.Variance == VarianceKind.Out)
            {
                exps.Add($"{genParamDefVar}.IsCovariant = true;");
            }
            else if (typeParam.AllowsRefLikeType)
            {
                context.EmitWarning("`allow ref struct` feature is not implemented yet.", typeParameterSyntax);
            }

            //https://github.com/adrianoc/cecilifier/issues/312
            // if (typeParam.HasNotNullConstraint)
            // {
            // }

            foreach (var type in typeParam.ConstraintTypes)
            {
                using var _ = LineInformationTracker.Track(context, type.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(), exps.Count);
                exps.Add($"{genParamDefVar}.Constraints.Add(new GenericParameterConstraint({context.TypeResolver.Resolve(type, ResolveTargetKind.TypeReference)}));");
            }
        }
    }

    private static void ProcessGenericTypeParameters(string memberDefVar, IVisitorContext context, string ownerQualifiedTypeName, IList<string> typeParamList, IList<string> exps)
    {
        for (int i = 0; i < typeParamList.Count; i++)
        {
            var genericParamName = typeParamList[i];
            var genParamDefVar = context.Naming.SyntheticVariable(typeParamList[i], ElementKind.GenericParameter);
            //TODO: Accept `variance` as a parameter. 
            exps.Add(GenericParameter(context, ownerQualifiedTypeName, memberDefVar, genericParamName, genParamDefVar, VarianceKind.None));
                
            exps.Add($"{memberDefVar}.GenericParameters.Add({genParamDefVar});");
        }
    }
    
    private static string GenericParameter(IVisitorContext context, string typeParameterOwnerVar, string genericParamName, string genParamDefVar, ITypeParameterSymbol typeParameterSymbol)
    {
        return GenericParameter(context, typeParameterSymbol.ContainingSymbol.ToDisplayString(), typeParameterOwnerVar, genericParamName, genParamDefVar, typeParameterSymbol.Variance);
    }
    
    private static string GenericParameter(IVisitorContext context, string ownerContainingTypeName, string typeParameterOwnerVar, string genericParamName, string genParamDefVar, VarianceKind variance)
    {
        context.DefinitionVariables.RegisterNonMethod(ownerContainingTypeName, genericParamName, VariableMemberKind.TypeParameter, genParamDefVar);
        return $"var {genParamDefVar} = new Mono.Cecil.GenericParameter(\"{genericParamName}\", {typeParameterOwnerVar}){Variance(variance)};";
    }

    private static string Variance(ITypeParameterSymbol typeParameterSymbol) => Variance(typeParameterSymbol.Variance);
    
    private static string Variance(VarianceKind variance)
    {
        return variance switch
        {
            VarianceKind.In => " { IsContravariant = true }",
            VarianceKind.Out => " { IsCovariant = true }",
            _ => string.Empty
        };
    }

    private static string LocalVariable(in LocalVariableDefinitionContext localVariableContext) => $"new VariableDefinition({localVariableContext.Type})";
    
    private ResolvedType ProcessRequiredModifiers(IVisitorContext context, ResolvedType originalType, bool isVolatile)
    {
        if (!isVolatile)
            return originalType;
        
        var id = context.Naming.RequiredModifier();
        context.Generate($"var {id} = new RequiredModifierType({context.TypeResolver.Resolve(context.RoslynTypeSystem.ForType(typeof(IsVolatile).FullName), ResolveTargetKind.TypeReference)}, {originalType});");
        
        return id;
    }
    
    private static string ParameterDoesNotHandleParamsKeywordOrDefaultValue(ITypeResolver resolver, string name, RefKind byRef, ResolvedType resolvedType, string? paramAttributes = null)
    {
        paramAttributes ??= Constants.ParameterAttributes.None;
        if (RefKind.None != byRef)
        {
            resolvedType = resolver.MakeByRefType(resolvedType);
        }

        return $"new ParameterDefinition(\"{name}\", {paramAttributes}, {resolvedType})";
    }
    
    IEnumerable<string> MethodBodyCore(IVisitorContext context, string methodName, IlContext ilContext, LocalVariableDefinitionContext[] localVariables, InstructionRepresentation[] instructions)
    {
        var tagToInstructionDefMapping = new Dictionary<string, string>();
        yield return $"{ilContext.AssociatedMethodVariable}.Body = new MethodBody({ilContext.AssociatedMethodVariable});"; 
        yield return $"{ilContext.AssociatedMethodVariable}.Body.InitLocals = true;";

        if (localVariables.Length > 0)
        {
            foreach (var localVariable in localVariables)
            {
                yield return $"{ilContext.AssociatedMethodVariable}.Body.Variables.Add({LocalVariable(localVariable)});";
            }
        }

        if (instructions.Length == 0)
            yield break;

        var methodInstVar = context.Naming.SyntheticVariable(methodName, ElementKind.LocalVariable);
        yield return $"var {methodInstVar} = {ilContext.AssociatedMethodVariable}.Body.Instructions;";

        // create `Mono.Cecil.Instruction` instances for each instruction that has a 'Tag'
        foreach (var inst in instructions.Where(inst => !inst.Ignore))
        {
            if (inst.Tag == null)
                continue;

            var instVar = context.Naming.SyntheticVariable(inst.Tag, ElementKind.Label);
            yield return $"var {instVar} = {ilContext.VariableName}.Create({inst.OpCode.ConstantName()}{OperandFor(inst)});";
            tagToInstructionDefMapping[inst.Tag] = instVar;
        }

        foreach (var inst in instructions.Where(inst => !inst.Ignore))
        {
            yield return inst.Tag != null
                ? $"{methodInstVar}.Add({tagToInstructionDefMapping[inst.Tag]});"
                : $"{methodInstVar}.Add({ilContext.VariableName}.Create({inst.OpCode.ConstantName()}{OperandFor(inst)}));";
        }        
        string OperandFor(InstructionRepresentation inst)
        {
            if (inst.Operand == null)
                return inst.BranchTargetTag?.Replace(inst.BranchTargetTag, $", {tagToInstructionDefMapping[inst.BranchTargetTag]}") ?? string.Empty;
            
            string operandValue = inst.Operand switch
            {
                CilToken token => token.VariableName,
                string str => str,
                DefinitionVariable definitionVariable => definitionVariable.VariableName,
                _ => inst.Operand.ToString()!
            };
            return $", {operandValue}";
        }
    }
}
