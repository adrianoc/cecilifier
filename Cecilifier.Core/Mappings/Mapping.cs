using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Cecilifier.Core.Mappings;

public class Mapping
{
    public MappingBlock Source { get; } = new();
    public CecilifiedMappingBlock Cecilified { get; } = new();

    [JsonIgnore] 
    public InlineArray16<string> AssociatedKeys;
    private int _associatedKeysCount;

#if DEBUG
    public string DebugAid; 
#endif

    public void AssociateWith(string associationKey)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(_associatedKeysCount, 16, nameof(AssociatedKeys));
        AssociatedKeys[_associatedKeysCount++] = associationKey;
    }
    
    public bool IsAssociatedWith(string keyToCheck) => MemoryExtensions.IndexOf(AssociatedKeys, keyToCheck) != -1;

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
