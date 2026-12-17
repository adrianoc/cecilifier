#nullable enable
using System.Diagnostics;
using Cecilifier.Core.AST;
using Cecilifier.Core.Mappings;

namespace Cecilifier.Core.ApiDriver;

/// <summary>
/// Defines a context used to define members with bodies, for instance methods, properties, events, etc.
/// </summary>
[DebuggerDisplay("BodiedMemberDefinitionContext({Member}, {Options}, {IlContext})")]
public record struct BodiedMemberDefinitionContext(MemberDefinitionContext Member, MemberOptions Options, IlContext? IlContext)
{
    public BodiedMemberDefinitionContext(string name, string nameAsValidIdentifier, string definitionVariable, string? parentDefinitionVariable, MemberOptions options, IlContext ilContext) :
        this(new MemberDefinitionContext(MemberKind.None, name, nameAsValidIdentifier, definitionVariable, parentDefinitionVariable), options, ilContext)
    {
    }
    
    public BodiedMemberDefinitionContext(string name, string definitionVariable, string? parentDefinitionVariable, MemberOptions options, IlContext ilContext) :
        this(new MemberDefinitionContext(MemberKind.None, name, definitionVariable, parentDefinitionVariable), options, ilContext)
    {
    }
}

public record struct X(IVisitorContext Context, Mapping Mapping, int Offset = 0)
{
    public DependentLineInformationTracker TrackRelated(IVisitorContext context)
    {
        Debug.Assert(Mapping != null);
        var mappingBlock = new MappingBlock
        {
            Begin = { Line = Context.CecilifiedLineNumber +Offset }
        };
            
        Mapping.Cecilified.Related.Add(mappingBlock);

        return new(Context, mappingBlock);
    }
}
