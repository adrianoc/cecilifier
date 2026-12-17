using System;
using System.Diagnostics;
using Cecilifier.Core.AST;

namespace Cecilifier.Core.Mappings;

#nullable enable

public readonly ref struct DependentLineInformationTracker(IVisitorContext context, MappingBlock mappingBlock) : IDisposable
{
    public void Dispose()
    {
        Debug.Assert(mappingBlock != null);
        mappingBlock.End.Line = context.CecilifiedLineNumber;
    }
}
