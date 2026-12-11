using System.Runtime.CompilerServices;
using Cecilifier.Core.AST;
using Cecilifier.Core.Extensions;
using Cecilifier.Core.TypeSystem;
using Microsoft.CodeAnalysis;

#nullable enable
namespace Cecilifier.Core.Misc
{
    public struct Utils
    {
        public static string ConstructorMethodName(bool isStatic) => $".{(isStatic ? Constants.Cecil.StaticConstructorName : Constants.Cecil.InstanceConstructorName)}";

        public static string? MakeGenericTypeIfAppropriate(IVisitorContext context, IEventSymbol memberSymbol, string fieldName)
        {
            if (!(memberSymbol.Type is INamedTypeSymbol ts) || !ts.IsGenericType || !memberSymbol.IsDefinedInCurrentAssembly(context))
                return null;

            var openTypeRef = context.TypeResolver.Resolve(memberSymbol.Type.OriginalDefinition, ResolveTargetKind.TypeReference);
            var declaringType = context.TypeResolver.Resolve(memberSymbol.ContainingType, ResolveTargetKind.TypeReference);
            var instantiatedGenericType = context.TypeResolver.MakeGenericInstanceType(memberSymbol.Type.OriginalDefinition.NameIncludingTypeParametersAndArguments(), openTypeRef, ts, ResolveTargetKind.Field);
            
            var fieldRefVar = context.Naming.MemberReference("fld_");
            var fieldRefStatements = context.ApiDefinitionsFactory.FieldReference(context, fieldRefVar, fieldName, instantiatedGenericType, declaringType);
            context.Generate(fieldRefStatements);

            return fieldRefVar;
        }

        /// <summary>
        /// Returns the line in which a call to the method was made
        /// Meant to be used inside string interpolation in order to take new lines into account when mapping from snippet to/from cecilified code.
        ///
        /// for instance:
        /// <example>
        ///     context.Generate($"""
        ///                            A:{Utils.GetCallIne(out var line)}
        ///                            .
        ///                            .
        ///                            .
        ///                            B:{GenerateSomeCode(line) }
        ///                       """);
        ///
        /// string GenerateSomeCode(int line, [CallerLinerNumber] int currentLine)
        /// {
        ///    // adds to the cecil/snippet mapping passing 'currentLine - line'  as the offset
        /// }
        /// </example>
        /// 
        /// If method 'GenerateSomeCode()' blindly adds to the cecil/snippet mapping the reported line for point 'B' in the cecilified code
        /// would be incorrect (offset by the # of lines between A and B). To fix that the code gets the line in # for point A, passes it
        /// to GenerateSomeCode() which in turns also records the line it is called and computes an offset used during the mapping.  
        /// </summary>
        /// <param name="outLine">location to store the line number</param>
        /// <param name="line">line number value to be stored. Provided by the compiler through 'CallerLIneNumber' attribute.</param>
        /// <returns>an empty string</returns>
        /// <seealso cref="Cecilifier.Core.Mappings.LineInformationTracker.Track()"/>
        public static string GetCallLine(out int outLine, [CallerLineNumber] int line = 0)
        {
            outLine = line;
            return string.Empty;
        }
        
        public static string BackingFieldNameForAutoProperty(string propertyName) => $"<{propertyName}>k__BackingField";
    }
}
