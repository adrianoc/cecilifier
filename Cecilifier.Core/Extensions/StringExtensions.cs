using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Cecilifier.Core.ApiDriver;
using Cecilifier.Core.ApiDriver.Handles;
using Cecilifier.Core.TypeSystem;

namespace Cecilifier.Core.Extensions
{
    public static class StringExtensions
    {
        public static string Indented(this string value) => IndentedCore($"{value}");
        private static string IndentedCore(ref CecilifierInterpolatedStringHandler value) => value.Result;
        
        public static string ToValidIdentifier(this string value) => Regex.Replace(value, "[^a-zA-Z0-9_]", "");
        
        public static int CountNewLines(this string value) => value.AsSpan().Count('\n');
        
        public static CilLocalVariableHandle AsLocalVariable(this string value) => new(value);
        public static CilToken AsToken(this string value) => new(value);
        public static CilToken AsToken(this ResolvedType value) => new(value.Expression);
        
        public static string GenericTypeNameFor<T>(this string typeName, IEnumerable<T> typeParameters)
        {
            var count = typeParameters.Count();
            return count > 0 ? $"{typeName}`{count}" : typeName;
        }

        public static int ComputeHashCode(this string[] values)
        {
            if (values == null) return 0;
            
            var hash = new HashCode();
            foreach (var v in values)
                hash.Add(v);
            
            return hash.ToHashCode();
        }
    }
}
