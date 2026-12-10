#nullable enable
using Cecilifier.Core.TypeSystem;
using Microsoft.CodeAnalysis.CSharp;

namespace Cecilifier.Core.ApiDriver;

public record struct LocalVariableDefinitionContext(string Name, ResolvedType Type, string MethodVariable, object ?DeclarationNode = null);
