using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata.DelayedDefinitions;

internal enum TypeParameterOwnerKind
{
    Type,
    Method
}

internal readonly record struct TypeParameterDefinitionRecord(IList<TypeParameterSyntax> TypeParameterSyntaxes, IList<string> TypeParameterNames, string EntityDefinitionVariable, TypeParameterOwnerKind OwnerKind, int OwnerIndex)
{
    // This may or may not match the `coded index` computed when the generated code runs. The important property here
    // is that sorting by CodeIndex matches the runtime sorting, i.e. it produces the same sequence.
    public int CodedIndex =>  (OwnerIndex << 1) | (OwnerKind ==  TypeParameterOwnerKind.Type ? 0 : 1);
}
