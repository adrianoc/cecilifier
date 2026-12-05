using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Cecilifier.ApiDriver.SystemReflectionMetadata.DelayedDefinitions;

internal record struct TypeParameterDefinitionRecord(IList<TypeParameterSyntax> TypeParameterSyntaxes, IList<string> TypeParameterNames, string MethodDefinitionVariable);
