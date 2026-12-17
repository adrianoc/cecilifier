using System.Collections.Generic;

namespace Cecilifier.Core.Mappings;

public class CecilifiedMappingBlock : MappingBlock
{
    public IList<MappingBlock> Related { get; } = new List<MappingBlock>();
    
    public override string ToString()
    {
        return $"{{{Begin}, {End}}} ({Related?.Count})";
    }
}
