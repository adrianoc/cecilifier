using System.Collections.Generic;

namespace Cecilifier.Core.Mappings;

#nullable enable

public class MappingComparer : IComparer<Mapping>
{
    public int Compare(Mapping? x, Mapping? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (y is null)
        {
            return 1;
        }

        if (x is null)
        {
            return -1;
        }

        if (x.Source.Begin.Line == y.Source.Begin.Line)
        {
            return x.Source.Begin.Column - y.Source.Begin.Column;
        }

        return x.Source.Begin.Line - y.Source.Begin.Line;
    }
}
