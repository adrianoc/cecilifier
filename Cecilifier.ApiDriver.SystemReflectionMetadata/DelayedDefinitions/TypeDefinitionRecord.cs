using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.AST;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata.DelayedDefinitions;

/// <summary>
/// 
/// </summary>
/// <param name="TypeReferenceVariable">Name of the variable that stores the type reference emitted to represent a type definition. See <see cref="TypeDefinitionVariable"/></param>
internal record struct TypeDefinitionRecord(string TypeReferenceVariable)
{
    /// <summary>
    /// Name of the variable that stores the type definition emitted to represent a type definition. This is only valid after the type has been processed. See <see cref="TypeReferenceVariable"/>
    /// </summary>
    public string? TypeDefinitionVariable { get; internal set; }

    /// <summary>
    /// The name of the variable representing the definition of the first method of the type. 
    /// </summary>
    public string? FirstMethodHandle { get; set; }
    
    public IList<PropertyDefinitionRecord> Properties { get; } = new List<PropertyDefinitionRecord>();
    
    public IList<EventDefinitionRecord> Events { get; } = new List<EventDefinitionRecord>();
    
    internal IList<FieldDefinitionRecord> Fields { get; } = new List<FieldDefinitionRecord>();

    public required DelayedTypeDefinitionAction DefinitionFunction { internal get; init; }

    public IList<Action<IVisitorContext, string>> Attributes { get; }  = new List<Action<IVisitorContext, string>>();
    
    public IList<MethodDefinitionRecord> Methods { get; } = new List<MethodDefinitionRecord>();
    
    public int Index { get; init; }
    public MemberKind Kind { get; init; }
}
