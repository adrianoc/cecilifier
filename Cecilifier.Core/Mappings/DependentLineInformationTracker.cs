using System;
using System.Diagnostics;
using Cecilifier.Core.AST;

namespace Cecilifier.Core.Mappings;

#nullable enable

public readonly ref struct DependentLineInformationTracker(IVisitorContext context, MappingBlock mappingBlock) : IDisposable
{
    public void Dispose()
    {
        if (!IsValid)
            return;
        
        Debug.Assert(mappingBlock != null);
        mappingBlock.End.Line = context.CecilifiedLineNumber;
    }

    public bool IsValid => context != null;

    public static DependentLineInformationTracker NotFound => new();
}
