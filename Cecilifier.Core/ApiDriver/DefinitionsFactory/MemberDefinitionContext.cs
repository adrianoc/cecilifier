#nullable enable
using System.Diagnostics;

namespace Cecilifier.Core.ApiDriver;

[DebuggerDisplay("MemberDefinitionContext(Name:{Name} ({Kind}), Variable:{DefinitionVariable}, ParentVariable: {ParentDefinitionVariable})")]
public readonly record struct MemberDefinitionContext(MemberKind Kind, string Name, string? NameAsValidIdentifier, string DefinitionVariable, string? ParentDefinitionVariable)
{
    public MemberDefinitionContext(MemberKind kind, string name, string definitionVariable, string? parentDefinitionVariable) : this(kind, name, null, definitionVariable, parentDefinitionVariable)
    {
    }
    
    /// <summary>
    /// The equivalent of the <see cref="Name"/> of the member with the guarantee it is safe to be used as an identifier in C# code.
    /// </summary>
    public string Identifier => NameAsValidIdentifier ?? Name;

    public string ContainingTypeName { get; init; } = string.Empty;
}
