using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Reflection.Emit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Cecilifier.Core.CodeGeneration;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.TypeSystem;
using Cecilifier.Core.Variables;

namespace Cecilifier.Core.AST;
public class InlineArrayProcessor
{
    internal static bool HandleInlineArrayConversionToSpan<TOperand>(IVisitorContext context, IlContext ilVar, ITypeSymbol fromType, SyntaxNode fromNode, OpCode opcode, TOperand operand)
    {
        int inlineArrayLength = InlineArrayLengthFrom(fromType);
        if (inlineArrayLength == -1)
            return false;
        
        if (!IsNodeUsedToInitializeSpanLocalVariable(context, fromNode)
            && !fromNode.IsUsedAsReturnValueOfType(context.SemanticModel)
            && !IsNodeAssignedToLocalVariable(context, fromNode)
            && !IsNodeUsedAsSpanArgument(context, fromNode))
            return false;
        
        // ldloca.s address of fromNode.
        // ldci4 fromNode.Length (size of the inline array)
        context.ApiDriver.WriteCilInstruction(context, ilVar, opcode, operand);
        context.ApiDriver.WriteCilInstruction(context, ilVar, OpCodes.Ldc_I4, inlineArrayLength);
        context.ApiDriver.WriteCilInstruction(context, ilVar, OpCodes.Call, InlineArrayAsSpanMethodFor(context, fromType).AsToken());
        return true;

        static bool IsNodeAssignedToLocalVariable(IVisitorContext context, SyntaxNode nodeToCheck)
        {
            if (nodeToCheck.Parent is not AssignmentExpressionSyntax assignmentExpression)
                return false;
           
            var lhs = context.SemanticModel.GetSymbolInfo(assignmentExpression.Left);
            if (lhs.Symbol == null)
                return false;

            return SymbolEqualityComparer.Default.Equals(lhs.Symbol.GetMemberType().OriginalDefinition, context.RoslynTypeSystem.SystemSpan);
        }
        
        static bool IsNodeUsedAsSpanArgument(IVisitorContext context, SyntaxNode nodeToCheck)
        {
            var parent = nodeToCheck.Parent;
            while (parent is MemberAccessExpressionSyntax p)
            {
                parent = p.Parent;
            }
            
            if (parent is not ArgumentSyntax argumentSyntax)
                return false;
           
            var argumentIndex = ((ArgumentListSyntax) argumentSyntax.Parent).Arguments.IndexOf(argumentSyntax);
            var invocation = argumentSyntax.FirstAncestorOrSelf<InvocationExpressionSyntax>();
            var associatedParameterSymbol = ((IMethodSymbol) context.SemanticModel.GetSymbolInfo(invocation.Expression).Symbol).Parameters.ElementAtOrDefault(argumentIndex);

            return SymbolEqualityComparer.Default.Equals(associatedParameterSymbol.Type.OriginalDefinition, context.RoslynTypeSystem.SystemSpan);
        }
        
        static bool IsNodeUsedToInitializeSpanLocalVariable(IVisitorContext context, SyntaxNode nodeToCheck)
        {
            var parent = nodeToCheck.Parent;
            if (!parent.IsKind(SyntaxKind.EqualsValueClause) || !parent.Parent.IsKind(SyntaxKind.VariableDeclarator))
                return false;

            var variableDeclaration = (VariableDeclarationSyntax) parent.Parent.Parent!;
            var declaredVariableType = context.SemanticModel.GetTypeInfo(variableDeclaration.Type);

            return SymbolEqualityComparer.Default.Equals(declaredVariableType.Type?.OriginalDefinition, context.RoslynTypeSystem.SystemSpan);
        }

        static string InlineArrayAsSpanMethodFor(IVisitorContext context, ITypeSymbol inlineArrayType)
        {
            return PrivateImplementationInlineArrayGenericInstanceMethodFor(
                context,
                PrivateImplementationDetailsGenerator.GetOrEmmitInlineArrayAsSpanMethod(context),
                inlineArrayType);
        }
    }

    /// <summary>
    /// The expression 'InlineArray[range]' returns a sliced Span{T} where 'T' is the element type of the inline array.
    /// All this method needs to do is to convert the inline array => Span{T} and use the same code that handles
    /// 'indexing' a Span{T} with ranges.  
    /// </summary>
    internal static bool TryHandleRangeElementAccess(IVisitorContext context, ExpressionVisitor expressionVisitor, IlContext ilVar, ElementAccessExpressionSyntax elementAccess, out ITypeSymbol elementType)
    {
        elementType = null;
        if (elementAccess.Expression.IsKind(SyntaxKind.ElementAccessExpression))
            return false;
        
        var storageSymbol = context.SemanticModel.GetSymbolInfo(elementAccess.Expression).Symbol.EnsureNotNull();
        var inlineArrayType = storageSymbol.GetMemberType();
        if (!inlineArrayType.TryGetAttribute<InlineArrayAttribute>(out _))
            return false;
        
        if (elementAccess.ArgumentList.Arguments.Count == 1 && SymbolEqualityComparer.Default.Equals(context.GetTypeInfo(elementAccess.ArgumentList.Arguments[0].Expression).Type, context.RoslynTypeSystem.SystemRange))
        {
            var storageVariableMemberKind = storageSymbol.ToVariableMemberKind();
            var memberParentName = storageVariableMemberKind == VariableMemberKind.LocalVariable ? string.Empty : storageSymbol.ContainingSymbol.ToDisplayString();
            
            // Takes the inline array and convert to a Span<T>
            var storageVariableVar = context.DefinitionVariables.GetVariable(elementAccess.Expression.ToString(), storageVariableMemberKind, memberParentName);
            storageVariableVar.ThrowIfVariableIsNotValid($"Definition variable for storage {storageSymbol.Name} not found.");
            
            var details = storageSymbol.LoadAddressDetailsForForMember();
            HandleInlineArrayConversionToSpan(context, ilVar, inlineArrayType, elementAccess, details.OpCode, details.Factory(storageVariableVar.VariableName));
            
            // at this point we have a Span<T> (for the inline array) at the top of the stack so just delegate to the visitor in charge of handling
            // indexing Span<T> with a range.
            elementAccess.Accept(new ElementAccessExpressionWithRangeArgumentVisitor(context, ilVar, expressionVisitor, targetAlreadyLoaded: true));
            return true;
        }

        return false;
    }
    
    internal static bool TryHandleIntIndexElementAccess(IVisitorContext context, IlContext ilVar, ElementAccessExpressionSyntax elementAccess, out ITypeSymbol elementType)
    {
        elementType = null;
        if (elementAccess.Expression.IsKind(SyntaxKind.ElementAccessExpression))
            return false;
        
        var inlineArrayType = context.SemanticModel.GetSymbolInfo(elementAccess.Expression).Symbol.EnsureNotNull().GetMemberType();
        if (!inlineArrayType.TryGetAttribute<InlineArrayAttribute>(out _))
            return false;
        
        ExpressionVisitor.Visit(context, ilVar, elementAccess.Expression);
        Debug.Assert(elementAccess.ArgumentList.Arguments.Count == 1);

        string method;
        if (elementAccess.ArgumentList.Arguments[0].Expression.TryGetLiteralValueFor(out int index) && index == 0)
        {
            method = InlineArrayFirstElementRefMethodFor(context, inlineArrayType);
        }
        else
        {
            ExpressionVisitor.Visit(context, ilVar, elementAccess.ArgumentList.Arguments[0].Expression);
            method = InlineArrayElementRefMethodFor(context, inlineArrayType);
        }
        context.ApiDriver.WriteCilInstruction(context, ilVar, OpCodes.Call, method.AsToken());

        elementType = InlineArrayElementTypeFrom(inlineArrayType);
        return true;
        
        static string InlineArrayFirstElementRefMethodFor(IVisitorContext context, ITypeSymbol inlineArrayType)
        {
            return PrivateImplementationInlineArrayGenericInstanceMethodFor(
                context,
                PrivateImplementationDetailsGenerator.GetOrEmmitInlineArrayFirstElementRefMethod(context),
                inlineArrayType);
        }
        
        static string InlineArrayElementRefMethodFor(IVisitorContext context, ITypeSymbol inlineArrayType)
        {
            return PrivateImplementationInlineArrayGenericInstanceMethodFor(
                context,
                PrivateImplementationDetailsGenerator.GetOrEmmitInlineArrayElementRefMethod(context),
                inlineArrayType);
        }
    }
    
    static string PrivateImplementationInlineArrayGenericInstanceMethodFor(IVisitorContext context, DefinitionVariable openGenericTypeVar, ITypeSymbol inlineArrayType)
    {
        IReadOnlyList<ResolvedType> resolvedTypeArguments = 
        [
            context.TypeResolver.Resolve(inlineArrayType, ResolveTargetKind.GenericTypeArgument), // TBuffer
            context.TypeResolver.Resolve(InlineArrayElementTypeFrom(inlineArrayType), ResolveTargetKind.GenericTypeArgument) // TElement
        ];
        return context.MemberResolver.MakeGeneticInstanceMethod(openGenericTypeVar.VariableName, openGenericTypeVar.MemberName, resolvedTypeArguments);
    }

    private static ITypeSymbol InlineArrayElementTypeFrom(ITypeSymbol inlineArrayType)
    {
        return ((IFieldSymbol) inlineArrayType.GetMembers().First()).Type;
    }
    
    private static int InlineArrayLengthFrom(ITypeSymbol rhsType)
    {
        return rhsType.TryGetAttribute<InlineArrayAttribute>(out var inlineArrayAttribute)
            ? (int) inlineArrayAttribute.ConstructorArguments.First().Value
            : -1;
    }
}
