using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Cecilifier.Core.TypeSystem;

namespace Cecilifier.Core.ApiDriver;

/// <summary>
/// Interpolated string handler used to produce correctly indented multiline strings.
///
/// <see cref="CecilifierContextBase"/> indents ony the first line of statements.
/// That means that in a multiline statement only its first line is properly indented.
///
/// For instance, without this handler (and assuming an indentation of 1 tab with 4 spaces each), the
/// following example:
///
/// ctx.Generate($"var x  = new SomeType(
///   {index}
/// );
///
/// would be formated as:
/// 
///     ctx.Generate($"var x  = new SomeType(
///   {index}
/// );
///
/// instead of:
///     ctx.Generate($"var x  = new SomeType(
///       {index}
///     );  
/// </summary>
[InterpolatedStringHandler]
public struct CecilifierInterpolatedStringHandler
{
    int lastIndent = 0;
    public CecilifierInterpolatedStringHandler(int literalLength, int formattedCount)
    {
        _sb = new StringBuilder(literalLength + formattedCount * 16);
    }

    public static int BaseIndentation { get; set; } = 0;

    public string Result => _sb.ToString();
    
    private StringBuilder _sb;
    
    public void AppendLiteral(string value)
    {
        lastIndent = WriteString(value, computeIndent: true);
    }
    
    public void AppendFormatted<T>(T value)
    {
        WriteString(value == null ? "null" : value.ToString(), typeof(T) == typeof(string) || typeof(T) == typeof(ResolvedType));
        lastIndent = 0;
    }

    private int WriteString(ReadOnlySpan<char> value, bool forceNewLineAtFirstLine = true, bool computeIndent = false)
    {
        var newLinesCount = value.Count('\n');
        Debug.Assert(newLinesCount < 256);
        
        Span<Range> ranges = stackalloc Range[newLinesCount + 1];
        value.Split(ranges, '\n');
        
        _sb.Append(value[ranges[0]]);
        
        Debug.Assert(lastIndent + BaseIndentation<= 512);
        Span<char> currentIndentation = stackalloc char[lastIndent + BaseIndentation];
        currentIndentation.Slice(0 , lastIndent).Fill(' ');
        currentIndentation.Slice(lastIndent).Fill('\t');
        
        for(int i = 1; i <= newLinesCount; i++)
        {
            _sb.AppendLine();
            _sb.Append(currentIndentation);
            _sb.Append(value[ranges[i]]);
        }

        if (!computeIndent)
            return -1;
        
        return value[ranges[newLinesCount]].Length;
    }
}
