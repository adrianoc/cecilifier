using System;
using System.Collections.Generic;
using System.Linq;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.Mappings;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Cecilifier.Core.AST
{
    internal class EnumDeclarationVisitor : SyntaxWalkerBase
    {
        private readonly INamedTypeSymbol _enumSymbol;
        private EnumMemberValueCollector _memberCollector;

        public EnumDeclarationVisitor(IVisitorContext context, INamedTypeSymbol enumSymbol) : base(context)
        {
            _enumSymbol = enumSymbol;
        }

        public override void VisitEnumDeclaration(EnumDeclarationSyntax node)
        {
            var enumTypeVariable = Context.Naming.Type(node);
            using var enumDeclarationLineInformationTracker = LineInformationTracker.Track(Context, node);
            enumDeclarationLineInformationTracker.AssociateWith(enumTypeVariable);
                
            Context.WriteComment($"Enum: {node.Identifier}");
            _memberCollector = new EnumMemberValueCollector();
            node.Accept(_memberCollector);

            var outerTypeVariable = Context.DefinitionVariables.GetVariable(_enumSymbol.ContainingType?.ToDisplayString(), VariableMemberKind.Type, _enumSymbol.ContainingType?.ContainingSymbol.ToDisplayString());
            var typeDef = Context.ApiDefinitionsFactory.Type(
                                                        Context,
                                                        new MemberDefinitionContext(MemberKind.Enum, _enumSymbol.Name, enumTypeVariable, outerTypeVariable.IsValid ? outerTypeVariable.VariableName : null) { Kind = MemberKind.Enum },
                                                        _enumSymbol.ContainingNamespace?.FullyQualifiedName() ?? string.Empty, 
                                                        TypeModifiersToCecil(_enumSymbol, node.Modifiers) + " | TypeAttributes.Sealed", 
                                                        Context.RoslynTypeSystem.SystemEnum, 
                                                        false, 
                                                        [], 
                                                        [], 
                                                        []);
            Context.Generate(typeDef);

            var parentName = _enumSymbol.ContainingSymbol.ToDisplayString();
            string declaringTypeName = _enumSymbol.ToDisplayString();
            using (Context.DefinitionVariables.WithCurrent(parentName, _enumSymbol.FullyQualifiedName(), VariableMemberKind.Type, enumTypeVariable))
            {
                //.class private auto ansi MyEnum
                var fieldVar = Context.Naming.LocalVariable(node);
                var definitionContext = new MemberDefinitionContext(MemberKind.Enum,"value__", "value__", fieldVar, enumTypeVariable);
                var valueFieldExp = Context.ApiDefinitionsFactory.Field(Context, definitionContext, declaringTypeName, Context.TypeResolver.Resolve(Context.RoslynTypeSystem.SystemInt32, ResolveTargetKind.Field), "FieldAttributes.SpecialName | FieldAttributes.RTSpecialName | FieldAttributes.Public", false, false);
                Context.Generate(valueFieldExp);

                HandleAttributesInMemberDeclaration(node.Identifier.Text, node.AttributeLists, enumTypeVariable, VariableMemberKind.Type);

                base.VisitEnumDeclaration(node);
            }
        }

        public override void VisitEnumMemberDeclaration(EnumMemberDeclarationSyntax node)
        {
            using var _ = LineInformationTracker.Track(Context, node);
            // Adds a field like:
            // .field public static literal valuetype xxx.MyEnum Second = int32(1)
            var enumMemberValue = _memberCollector[node];
            var enumVarDef = Context.DefinitionVariables.GetLastOf(VariableMemberKind.Type);

            var enumMemberSymbol = Context.SemanticModel.GetDeclaredSymbol(node).EnsureNotNull();
            var fieldVar = Context.Naming.LocalVariable(node);
            var declaringTypeName = enumMemberSymbol.ContainingSymbol.ToDisplayString();
            
            // Some Api Drivers have different syntaxes/apis for type resolution depending on the usage of the resolve type (is it used as a field type? parameter?
            // method return? etc) so we can't reuse 'enumVarDef' (which represents the resolved enum type encoded to be used in a type definition).  
            // Re-resolve the enum type  in a way that it will return a valid reference to be used as a field type.
            var enumType = Context.TypeResolver.Resolve(Context.SemanticModel.GetDeclaredSymbol(node.Parent).EnsureNotNull<ISymbol, INamedTypeSymbol>(), new TypeResolutionContext(ResolveTargetKind.Field, TypeResolutionOptions.IsValueType));
            var exp = Context.ApiDefinitionsFactory.Field(Context, new MemberDefinitionContext(MemberKind.Field, node.Identifier.ValueText, fieldVar, enumVarDef.VariableName), declaringTypeName, enumType, "FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.Public | FieldAttributes.HasDefault", false, false, enumMemberValue);
            Context.Generate(exp);

            HandleAttributesInMemberDeclaration(node.Identifier.Text, node.AttributeLists, fieldVar, VariableMemberKind.Field);

            base.VisitEnumMemberDeclaration(node);
        }

        private class EnumMemberValueCollector : CSharpSyntaxVisitor<int>
        {
            private readonly Dictionary<EnumMemberDeclarationSyntax, int> _dict = new Dictionary<EnumMemberDeclarationSyntax, int>();
            private EnumDeclarationSyntax _enum;
            private int _lastEnumMemberValue = -1;

            public int this[EnumMemberDeclarationSyntax member] => _dict[member];

            public override int VisitEnumDeclaration(EnumDeclarationSyntax node)
            {
                _enum = node;
                foreach (var member in node.Members)
                {
                    member.Accept(this);
                }

                return 0;
            }

            public override int VisitEnumMemberDeclaration(EnumMemberDeclarationSyntax node)
            {
                if (_dict.TryGetValue(node, out var existingValue))
                {
                    // We may have already visited this due to some other enum member referencing this one before its declaration.
                    _lastEnumMemberValue = existingValue;
                    return existingValue;
                }

                int value;
                if (node.EqualsValue != null)
                {
                    value = node.EqualsValue.Value.Accept(this);
                }
                else
                {
                    value = _lastEnumMemberValue + 1;
                }

                _dict[node] = value;
                _lastEnumMemberValue = value;

                return value;
            }

            public override int VisitLiteralExpression(LiteralExpressionSyntax node)
            {
                return node.TryGetLiteralValueFor<int>(out var value) 
                    ? value 
                    : throw new InvalidOperationException($"Invalid literal type: {node}");
            }

            public override int VisitBinaryExpression(BinaryExpressionSyntax node)
            {
                var leftValue = node.Left.Accept(this);
                var rightValue = node.Right.Accept(this);

                switch (node.OperatorToken.Kind())
                {
                    case SyntaxKind.PlusToken:
                        return leftValue + rightValue;
                    case SyntaxKind.MinusToken:
                        return leftValue - rightValue;
                    case SyntaxKind.AsteriskToken:
                        return leftValue * rightValue;
                }

                throw new InvalidOperationException($"Operator {node.OperatorToken} is not supported yet as enum member initializer");
            }

            public override int VisitIdentifierName(IdentifierNameSyntax node)
            {
                var enumMember = _enum.Members.SingleOrDefault(em => em.Identifier.ValueText == node.Identifier.ValueText);
                if (!_dict.TryGetValue(enumMember, out var value))
                {
                    enumMember.Accept(this);
                }

                return _dict[enumMember];
            }
        }
    }
}
