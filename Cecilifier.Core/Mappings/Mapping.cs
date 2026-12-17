using System.Diagnostics.CodeAnalysis;

namespace Cecilifier.Core.Mappings;

public class Mapping
{
    public MappingBlock Source { get; } = new();
    public CecilifiedMappingBlock Cecilified { get; } = new();
    public string AssociatedKey { get; set; }

#if DEBUG
    public string DebugAid; 
#endif

    [ExcludeFromCodeCoverage]
    public override string ToString()
    {
#if DEBUG
        return $"[{DebugAid}] {Source} <-> {Cecilified}";
#else
        return $"{Source} <-> {Cecilified}";
#endif
    }
}
