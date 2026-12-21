using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.AST;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata.DelayedDefinitions;

internal delegate void DelayedTypeDefinitionAction(SystemReflectionMetadataContext context, ref TypeDefinitionRecord definitionRecord);

/// <summary>
/// System.Reflection.Metadata model requires members (methods, field) as well as parameters
/// to be defined before the containing member (type, method, property) whereas Cecilifier
/// follows Roslyn model, in which type definitions are processed first, followed by its
/// member definitions.
///
/// Upon visiting types/members, SRM driver adds a type/member *reference* and postpones
/// the related type/member *definition* when finishing visiting types.
///
/// Handling of Generic Type Parameters (ECMA 335 II.22.20) are more elaborated due to SRM
/// requiring them to be added in **sorted order** of its `owner coded index`, i.e. a coded
/// index for an entry in TypeOrMethodDef table, which is encoded as:
/// <![CDATA[
///             (type_or_method_index << 1) | tag
/// ]]>
///
/// where `tag` is defined as 0 for types and 1 for methods (ECMA 335 II.24.2.6).
///
/// For instance given a C# code defining the following generic members (the numbers in the name
/// representing the index in the respective metadata table and the number in the parentheses
/// represents the coded index for the type/member):
/// <![CDATA[
/// Class_1<T>      (1 << 1) | 0 = 2)
///     M_1<T1>     (1 << 1) | 1 = 3)
///     M_2<T2>     (2 << 1) | 1 = 5)
///     M_3<T3>     (3 << 1) | 1 = 7)
/// ]]>
///
/// Adding the generic parameters in the same order they appear in the code satisfies the sorting requirement
/// but simply adding another type (M_4 method is not even needed) would add the generic type parameters
/// with owners in the order: 2, 3, 5, 7, 4, 9 which clearly violates the sorting requirement:
/// 
/// <![CDATA[
/// Class_1<T>      (1 << 1) | 0 = 2)
///     M_1<T1>     (1 << 1) | 1 = 3)
///     M_2<T2>     (2 << 1) | 1 = 5)
///     M_3<T3>     (3 << 1) | 1 = 7)
/// Class_2<T4>     (2 << 1) | 0 = 4)
///     M_4<T5>     (4 << 1) | 1 = 9)
/// ]]>
///
/// To ensure sorting requirement is satisfied we keep track of each added generic type parameter
/// (recording the `index` of its parent) processing them when finishing visiting all the source code.
///</summary>
/// <remarks>
/// 
/// </remarks>
public class DelayedDefinitionsManager
{
    private readonly Dictionary<string, TypeDefinitionRecord> _postponedTypeDefinitions = new();
    private readonly List<string> _typeDefinitionOrder = new();
    private readonly SortedSet<TypeParameterDefinitionRecord> _typeParameters = new(TypeParameterDefinitionRecordComparer.Instance);

    private int _methodCount = 0;
    private int _typeCount = 1; // Every assembly has a type named <module>, so we start with 1

    internal void RegisterTypeDefinition(string typeVarName, MemberKind kind, DelayedTypeDefinitionAction action)
    {
        _postponedTypeDefinitions.Add(typeVarName, new TypeDefinitionRecord(typeVarName)
        {
            DefinitionFunction = action,
            FirstMethodHandle = null,
            Index = _typeCount++,
            Kind = kind
        });
        
        _typeDefinitionOrder.Add(typeVarName);
    }

    internal void RegisterMethodDefinition(string declaringTypeVarName, string methodVar, Func<SystemReflectionMetadataContext, MethodDefinitionRecord, string> newMethodFunc)
    {
        ref var declaringTypeRecord = ref CollectionsMarshal.GetValueRefOrNullRef(_postponedTypeDefinitions, declaringTypeVarName);
        Debug.Assert(!Unsafe.IsNullRef(ref declaringTypeRecord));
        
        declaringTypeRecord.Methods.Add(new MethodDefinitionRecord(newMethodFunc, methodVar, _methodCount++));
    }
    
    internal void RegisterFieldDefinition(string declaringTypeVarName, in FieldDefinitionRecord field)
    {
        ref var typeRecordOrNullRef = ref CollectionsMarshal.GetValueRefOrNullRef(_postponedTypeDefinitions, declaringTypeVarName);
        Debug.Assert(!Unsafe.IsNullRef(ref typeRecordOrNullRef), $"[Field Index: {field.Index}] The type '{declaringTypeVarName}' has not been registered yet.");
        
        typeRecordOrNullRef.Fields.Add(field);
    }

    public int RegisterLocalVariable(LocalVariableDefinitionContext localVariableDefinitionContext, Action<IVisitorContext, string, ResolvedType> action)
    {
        var localVariable = new LocalVariableRecord(localVariableDefinitionContext.Name, localVariableDefinitionContext.DeclarationNode, localVariableDefinitionContext.Type, action);

        var method = _postponedTypeDefinitions.Values.SelectMany(ptd => ptd.Methods).Single(pmd => pmd.MethodVariable == localVariableDefinitionContext.MethodVariable);
        Debug.Assert(method != null, $"Method with variable name {localVariableDefinitionContext.MethodVariable} was not found.");

        method.LocalVariables.Add(localVariable);
        return method.LocalVariables.Count - 1;
    }
    
    public void RegisterProperty(string propertyName,string propertyDefinitionVariable, string declaringTypeName, List<ParameterSpec> parameters, ResolvedType propertyType, Action<IVisitorContext, string, string, string, List<ParameterSpec>, ResolvedType> propertyProcessor)
    {
        GetCurrentTypeDefinition().Properties.Add(new PropertyDefinitionRecord(propertyName, propertyDefinitionVariable, declaringTypeName, parameters, propertyType, propertyProcessor));
    }
    
    public void RegisterEvent(string eventName,string propertyDefinitionVariable, string declaringTypeName, Action<IVisitorContext, string, string, string> eventProcessor)
    {
        GetCurrentTypeDefinition().Events.Add(new EventDefinitionRecord(eventName, propertyDefinitionVariable, declaringTypeName, eventProcessor));
    }

    internal void RegisterTypeParameters(IList<TypeParameterSyntax> typeParameters, string entityDefVar, TypeParameterOwnerKind ownerKind, int index)
    {
        if (typeParameters.Count == 0)
            return;

        _typeParameters.Add(new TypeParameterDefinitionRecord(typeParameters, [], entityDefVar, ownerKind, index));
    }
    
    internal void RegisterTypeParameters(IList<string> typeParameters, string entityDefVar, TypeParameterOwnerKind ownerKind, int index)
    {
        if (typeParameters.Count == 0)
            return;
        
        _typeParameters.Add(new TypeParameterDefinitionRecord([], typeParameters, entityDefVar, ownerKind, index));
    }

    /*
     * In order to ensure generic type parameter table respects the sorting rules from ECMA 335
     * we need to emit the type parameters for methods only after emitting all types whence we postpone it.
     */
    public void EmitTypeParameters(IVisitorContext context)
    {
        if (_typeParameters.Count == 0)
            return;
        
        context.WriteComment("Type parameters sorted by owner (coded index)");
        foreach (var typeParameter in _typeParameters)
        {
            using var _ = LineInformationTracker.TryTrackRelated(context, typeParameter.EntityDefinitionVariable);
            if (typeParameter.TypeParameterSyntaxes.Count > 0)
            {
                SRMUtils.AddTypeParameters(context, typeParameter.TypeParameterSyntaxes, typeParameter.EntityDefinitionVariable);
            }
            else if(typeParameter.TypeParameterNames.Count > 0)
            {
                SRMUtils.AddTypeParameters(context, typeParameter.TypeParameterNames, typeParameter.EntityDefinitionVariable);
            }
        }
    }
    
    /// <summary>
    /// This method must be invoked after the member has been registered with the DelayedDefinitionsManager, in most cases
    /// this means after the equivalent method in <see cref="Cecilifier.Core.ApiDriver.DefinitionsFactory.IApiDriverDefinitionsFactory"/> has been invoked.
    /// </summary>
    public void AddAttributeEmitterToCurrentMember(VariableMemberKind kind, Action<IVisitorContext, string> attributeEmitter)
    {
        ref var currentType = ref GetCurrentTypeDefinition();
        if (kind == VariableMemberKind.Type)
        {
            currentType.Attributes.Add(attributeEmitter);
        }
        else if (kind == VariableMemberKind.Field)
        {
            currentType.Fields[^1].Attributes.Add(attributeEmitter);
        }
    }

    public string GetTypeDefinitionVariableFromTypeReferenceVariable(string typeReferenceVariable)
    {
        var associatedRecord = _postponedTypeDefinitions.Single(rec => rec.Value.TypeReferenceVariable == typeReferenceVariable).Value;
        return string.IsNullOrWhiteSpace(associatedRecord.TypeDefinitionVariable) 
            ? throw new InvalidOperationException($"The 'type definition variable' for the type reference '{typeReferenceVariable}' has not been set.") 
            : associatedRecord.TypeDefinitionVariable;
    }

    internal void ProcessDefinitions(SystemReflectionMetadataContext context)
    {
        if (_postponedTypeDefinitions.Count == 0)
            return;

        foreach (var typeVarName in _typeDefinitionOrder)
        {
            ref var typeRecord = ref CollectionsMarshal.GetValueRefOrNullRef(_postponedTypeDefinitions, typeVarName);
            Debug.Assert(!Unsafe.IsNullRef(ref typeRecord));
            
            foreach (var methodRecord in typeRecord.Methods)
            {
                var methodHandleVariableName = methodRecord.DefinitionFunction(context, methodRecord);
                typeRecord.FirstMethodHandle ??= methodHandleVariableName;
            }
            
            typeRecord.FirstMethodHandle ??= ApiDriverConstants.MethodDefinitionTableNextAvailableEntry;
            typeRecord.DefinitionFunction(context, ref typeRecord);
        }
        _postponedTypeDefinitions.Clear();
        _typeDefinitionOrder.Clear();
    }

    private ref TypeDefinitionRecord GetCurrentTypeDefinition()
    {
        // This assumes that the last type definition is the current one. This may not hold true if we need to process types in a mixed order (e.g. start processing A then
        // need to emit B and when finishing processing B we get back to process A. After getting back to A this method will incorrectly return B as the current type.
        // We may need to revisit this and track the current type in a stack (and push/pop accordingly when visiting/processing types).
        Debug.Assert(_typeDefinitionOrder.Count > 0);
        var currentTypeVarName = _typeDefinitionOrder[^1];

        ref var valueRefOrNullRef = ref CollectionsMarshal.GetValueRefOrNullRef(_postponedTypeDefinitions, currentTypeVarName);
        Debug.Assert(!Unsafe.IsNullRef(ref valueRefOrNullRef));
        
        return ref valueRefOrNullRef;
    }
}

internal class TypeParameterDefinitionRecordComparer : IComparer<TypeParameterDefinitionRecord>
{
    public static IComparer<TypeParameterDefinitionRecord>? Instance { get; } = new TypeParameterDefinitionRecordComparer();

    public int Compare(TypeParameterDefinitionRecord x, TypeParameterDefinitionRecord y)
    {
        return x.CodedIndex - y.CodedIndex;
    }
}
